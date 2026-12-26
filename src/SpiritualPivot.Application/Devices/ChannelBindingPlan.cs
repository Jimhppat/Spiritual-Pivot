using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Devices;

/// <summary>有路数的模块和它的型号。</summary>
public sealed record LineModule(DeviceDefinition Device, DeviceModel Model)
{
    public int LineCount => Model.LineCount;
}

/// <summary>同名通道为一列，从指定的路开始往下排。</summary>
/// <param name="StartDevice">为 null 时与上一列共用队伍，挨着接。</param>
public sealed record ChannelColumn(string Name, Guid? StartDevice, int StartLine = 1);

/// <summary>批量映射的预排结果，有任何问题时不能使用。</summary>
/// <param name="Conflicts">要用的路已被不参与的通道占用。</param>
/// <param name="Overlaps">两条队伍排到了同一路，列出后排到的。</param>
/// <param name="Unplaced">排不下的通道。</param>
public sealed record ChannelBindingPlan(IReadOnlyList<ChannelBinding> Bindings, IReadOnlyList<ChannelBinding> Conflicts,
    IReadOnlyList<ChannelBinding> Overlaps, IReadOnlyList<Guid> Unplaced)
{
    public bool CanApply => Bindings.Count > 0 && Conflicts.Count == 0 && Overlaps.Count == 0 && Unplaced.Count == 0;

    /// <summary>各队伍按节点顺序依次取路，缺少的通道不占路。</summary>
    /// <param name="scope">范围内的通道，按物理顺序。</param>
    public static ChannelBindingPlan Create(IReadOnlyList<ChannelTwin> scope, IReadOnlyList<ChannelColumn> columns,
        IReadOnlyList<LineModule> modules, IEnumerable<ChannelBinding> current)
    {
        var nodes = scope.GroupBy(channel => channel.NodeId)
            .Select(group => group.ToDictionary(channel => channel.Name, channel => channel.Id, TopologyTree.NameComparer)).ToArray();
        var functions = scope.ToLookup(channel => channel.Name, channel => channel.Function, TopologyTree.NameComparer);
        var bindings = new List<ChannelBinding>();
        var unplaced = new List<Guid>();
        foreach (var queue in Queues(columns))
        {
            var channels = nodes.SelectMany(node => queue.Where(column => node.ContainsKey(column.Name)).Select(column => node[column.Name])).ToArray();
            var lines = LinesFrom(Suitable(queue, functions, modules), queue[0].StartDevice!.Value, queue[0].StartLine).Take(channels.Length).ToArray();
            bindings.AddRange(lines.Select((line, index) => new ChannelBinding(channels[index], line.DeviceId, line.Line)));
            unplaced.AddRange(channels.Skip(lines.Length));
        }

        var moving = bindings.Select(item => item.ChannelId).Concat(unplaced).ToHashSet();
        var wanted = bindings.Select(item => (item.DeviceId, item.Line)).ToHashSet();
        var used = new HashSet<(Guid, int)>();
        return new(bindings,
            [.. current.Where(item => !moving.Contains(item.ChannelId) && wanted.Contains((item.DeviceId, item.Line)))],
            [.. bindings.Where(item => !used.Add((item.DeviceId, item.Line)))], unplaced);
    }

    private static List<List<ChannelColumn>> Queues(IReadOnlyList<ChannelColumn> columns)
    {
        var queues = new List<List<ChannelColumn>>();
        foreach (var column in columns)
        {
            if (column.StartDevice is not null) queues.Add([column]);
            else if (queues.Count > 0) queues[^1].Add(column);
            else throw new InvalidOperationException($"通道“{column.Name}”前面没有可以接的通道，请选择起始模块。");
        }
        return queues;
    }

    /// <summary>队伍里的功能都能做的模块，起始模块做不了时说明原因。</summary>
    private static IReadOnlyList<LineModule> Suitable(
        List<ChannelColumn> queue, ILookup<string, ChannelFunction> functions, IReadOnlyList<LineModule> modules)
    {
        var start = modules.FirstOrDefault(module => module.Device.Id == queue[0].StartDevice);
        foreach (var column in queue)
            foreach (var function in functions[column.Name].Distinct())
            {
                if (function == ChannelFunction.None) throw new InvalidOperationException($"通道“{column.Name}”还没有选择功能。");
                if (start?.Model.Supports(function) == false)
                    throw new InvalidOperationException(
                        $"模块“{start.Device.Name}”不能做“{ChannelFunctions.TextOf(function)}”，请为通道“{column.Name}”另选起始模块。");
            }

        var needed = queue.SelectMany(column => functions[column.Name]).ToHashSet();
        return [.. modules.Where(module => needed.All(module.Model.Supports))];
    }

    // 一个模块排满接下一个，各模块路数可以不同。
    private static IEnumerable<(Guid DeviceId, int Line)> LinesFrom(IReadOnlyList<LineModule> modules, Guid startDevice, int startLine) =>
        modules.SkipWhile(module => module.Device.Id != startDevice).SelectMany((module, index) =>
            Enumerable.Range(1, module.LineCount).Skip(index == 0 ? startLine - 1 : 0).Select(line => (module.Device.Id, line)));
}
