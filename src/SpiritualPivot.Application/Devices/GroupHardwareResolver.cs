using SpiritualPivot.Application.Connections;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Application.Devices;

/// <summary>离线编译控制组硬件路由所需的只读项目快照与驱动能力。</summary>
public sealed record HardwareRouteContext(
    IReadOnlyList<ChannelTwin> Channels,
    IReadOnlyList<ChannelBinding> Bindings,
    IReadOnlyList<BusDefinition> Buses,
    IReadOnlyList<DeviceDefinition> Devices,
    Func<DeviceDefinition, DeviceModel> ModelOf,
    bool RequireHardwareBindings = true);

/// <summary>单条逻辑通道解析后的物理总线、模块与路号目标。</summary>
public sealed record ResolvedChannelTarget(
    Guid NodeId,
    string NodePath,
    Guid ChannelId,
    string ChannelName,
    ChannelFunction ChannelFunction,
    Guid BusId,
    string BusName,
    Guid DeviceId,
    string DeviceName,
    string Station,
    int Line);

/// <summary>某一流程功能在当前控制组下解析出的硬件通道目标集合。</summary>
public sealed record GroupFunctionHardware(
    string FunctionCode,
    string Category,
    ChannelFunction ChannelFunction,
    IReadOnlyList<FunctionMode> RequiredModes,
    IReadOnlyList<ResolvedChannelTarget> Targets);

/// <summary>按能力契约、控制组物理范围与驱动能力确定性编译硬件路由。</summary>
internal static class GroupHardwareResolver
{
    public static IReadOnlyList<GroupFunctionHardware> Resolve(
        ControlPlan controlPlan,
        IReadOnlyList<FlowFunctionCapability> demands,
        HardwareRouteContext hardware,
        List<string> issues)
    {
        ArgumentNullException.ThrowIfNull(hardware.Channels);
        ArgumentNullException.ThrowIfNull(hardware.Bindings);
        ArgumentNullException.ThrowIfNull(hardware.Buses);
        ArgumentNullException.ThrowIfNull(hardware.Devices);
        ArgumentNullException.ThrowIfNull(hardware.ModelOf);

        if (demands.Count == 0 || controlPlan.Nodes.Count == 0) return [];

        var index = BuildIndex(controlPlan, hardware, issues);
        var groups = new List<GroupFunctionHardware>();
        var usedLines = new Dictionary<(Guid DeviceId, int Line), string>();
        foreach (var demand in demands)
        {
            if (hardware.RequireHardwareBindings)
                CheckLeafCoverage(controlPlan, demand, index, issues);
            else
                CheckSimulationDemandCoverage(controlPlan, demand, index, issues);

            var targets = ResolveDemandTargets(controlPlan, demand, hardware, index, usedLines, issues);
            if (targets.Count > 0)
                groups.Add(new(demand.FunctionCode, demand.Category, demand.ChannelFunction, demand.RequiredModes, targets));
        }
        return Array.AsReadOnly(groups.ToArray());
    }

    private static RouteIndex BuildIndex(ControlPlan controlPlan, HardwareRouteContext hardware, List<string> issues)
    {
        var nodesById = controlPlan.Nodes.ToDictionary(n => n.NodeId);
        var channelsByNode = hardware.Channels.ToLookup(c => c.NodeId);
        var groupChannels = controlPlan.Channels.ToHashSet();
        var bindingByChannel = new Dictionary<Guid, ChannelBinding>();
        foreach (var binding in hardware.Bindings)
        {
            if (!bindingByChannel.TryAdd(binding.ChannelId, binding) && groupChannels.Contains(binding.ChannelId))
                AddUniqueIssue(issues, $"通道 {binding.ChannelId:D} 存在重复的硬件映射记录。");
        }
        var busById = hardware.Buses.ToDictionary(b => b.Id);
        var deviceById = hardware.Devices.ToDictionary(d => d.Id);
        return new(nodesById, channelsByNode, bindingByChannel, busById, deviceById);
    }

    private static void CheckSimulationDemandCoverage(
        ControlPlan controlPlan, FlowFunctionCapability demand, RouteIndex index, List<string> issues)
    {
        var hasAny = controlPlan.Nodes.Any(node => index.ChannelsByNode[node.NodeId].Any(c => c.Function == demand.ChannelFunction));
        if (!hasAny)
            AddUniqueIssue(issues, $"当前控制组缺少“{ChannelFunctions.TextOf(demand.ChannelFunction)}”逻辑通道，无法执行该配方。");
    }

    private static void CheckLeafCoverage(
        ControlPlan controlPlan, FlowFunctionCapability demand, RouteIndex index, List<string> issues)
    {
        var fnText = ChannelFunctions.TextOf(demand.ChannelFunction);
        foreach (var leaf in controlPlan.Nodes)
        {
            if (!leaf.IsLeaf || HasMatchingChannelInScope(leaf, demand.ChannelFunction, index)) continue;
            var hasUnset = index.ChannelsByNode[leaf.NodeId].Any(c => c.Function == ChannelFunction.None);
            var detail = hasUnset ? "（存在未选功能的通道）" : "";
            AddUniqueIssue(issues, $"{leaf.Path} 缺少“{fnText}”通道{detail}，请在通道映射页配置。");
        }
    }

    // 仅在控制组物理范围内向上查，不越界到组外上级节点。
    private static bool HasMatchingChannelInScope(ControlScopeNode leaf, ChannelFunction required, RouteIndex index)
    {
        var visited = new HashSet<Guid>();
        for (ControlScopeNode? current = leaf; current is not null && visited.Add(current.NodeId);
             current = current.ParentId is { } parentId && index.NodesById.TryGetValue(parentId, out var parent) ? parent : null)
        {
            if (index.ChannelsByNode[current.NodeId].Any(c => c.Function == required)) return true;
        }
        return false;
    }

    private static IReadOnlyList<ResolvedChannelTarget> ResolveDemandTargets(
        ControlPlan controlPlan,
        FlowFunctionCapability demand,
        HardwareRouteContext hardware,
        RouteIndex index,
        Dictionary<(Guid DeviceId, int Line), string> usedLines,
        List<string> issues)
    {
        var targets = new List<ResolvedChannelTarget>();
        var seen = new HashSet<Guid>();
        foreach (var node in controlPlan.Nodes)
        {
            foreach (var channel in index.ChannelsByNode[node.NodeId])
            {
                if (channel.Function != demand.ChannelFunction || !seen.Add(channel.Id)) continue;
                var target = ResolveChannel(node, channel, demand, hardware, index, issues);
                if (target is null) continue;
                var label = $"{target.NodePath} / {target.ChannelName}";
                if (!usedLines.TryAdd((target.DeviceId, target.Line), label))
                {
                    if (hardware.RequireHardwareBindings)
                        AddUniqueIssue(issues, $"模块“{target.DeviceName}”第 {target.Line} 路被多个通道重复映射（{usedLines[(target.DeviceId, target.Line)]} 与 {label}）。");
                    continue;
                }
                targets.Add(target);
            }
        }
        return Array.AsReadOnly(targets.ToArray());
    }

    // 每条通道按绑定→设备→驱动→路号→功能→模式顺序短路校验。
    private static ResolvedChannelTarget? ResolveChannel(
        ControlScopeNode node,
        ChannelTwin channel,
        FlowFunctionCapability demand,
        HardwareRouteContext hardware,
        RouteIndex index,
        List<string> issues)
    {
        var strict = hardware.RequireHardwareBindings;
        if (!index.BindingByChannel.TryGetValue(channel.Id, out var binding))
        {
            if (strict) AddUniqueIssue(issues, $"{node.Path} / {channel.Name} 尚未映射到硬件模块。");
            return null;
        }
        if (!index.DeviceById.TryGetValue(binding.DeviceId, out var device) || !index.BusById.TryGetValue(device.BusId, out var bus))
        {
            if (strict) AddUniqueIssue(issues, $"{node.Path} / {channel.Name} 映射的模块或总线不存在。");
            return null;
        }
        var model = hardware.ModelOf(device);
        if (model.IsMissing)
        {
            if (strict) AddUniqueIssue(issues, $"模块“{device.Name}”缺少驱动（{device.Model}）。");
            return null;
        }
        if (binding.Line < 1 || binding.Line > model.LineCount)
        {
            if (strict) AddUniqueIssue(issues, $"模块“{device.Name}”第 {binding.Line} 路超出驱动路数上限（{model.LineCount}）。");
            return null;
        }
        if (!model.Supports(demand.ChannelFunction))
        {
            if (strict) AddUniqueIssue(issues, $"模块“{device.Name}”第 {binding.Line} 路不支持“{ChannelFunctions.TextOf(demand.ChannelFunction)}”功能。");
            return null;
        }
        if (!CheckRequiredModes(device, binding.Line, model, demand.RequiredModes, strict, issues))
            return null;

        return new(node.NodeId, node.Path, channel.Id, channel.Name, channel.Function,
            bus.Id, bus.Name, device.Id, device.Name, device.Address, binding.Line);
    }

    private static bool CheckRequiredModes(
        DeviceDefinition device,
        int line,
        DeviceModel model,
        IReadOnlyList<FunctionMode> requiredModes,
        bool strict,
        List<string> issues)
    {
        var ok = true;
        foreach (var mode in requiredModes)
        {
            if (model.Modes.Contains(mode)) continue;
            ok = false;
            if (strict) AddUniqueIssue(issues, $"模块“{device.Name}”第 {line} 路不支持“{ChannelFunctions.TextOf(mode)}”模式。");
        }
        return ok;
    }

    private static void AddUniqueIssue(List<string> issues, string message)
    {
        if (!issues.Contains(message)) issues.Add(message);
    }

    private sealed record RouteIndex(
        Dictionary<Guid, ControlScopeNode> NodesById,
        ILookup<Guid, ChannelTwin> ChannelsByNode,
        Dictionary<Guid, ChannelBinding> BindingByChannel,
        Dictionary<Guid, BusDefinition> BusById,
        Dictionary<Guid, DeviceDefinition> DeviceById);
}
