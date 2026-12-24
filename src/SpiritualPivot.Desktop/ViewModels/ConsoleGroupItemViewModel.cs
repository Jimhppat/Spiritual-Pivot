using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制台中的一个控制组。</summary>
public sealed class ConsoleGroupItemViewModel : ConsoleItemViewModel
{
    private readonly Guid[] _channels;
    private readonly ChannelRuntime? _runtime;

    internal ConsoleGroupItemViewModel(ControlGroup group, IReadOnlyList<TopologyNode> nodes,
        ILookup<Guid, Guid> channelsByNode, ChannelRuntime? runtime) : base(group.Id, group.Name,
            nodes.Count == 0 ? "无节点" : nodes.Any(node => channelsByNode.Contains(node.Id)) ? "未接入设备" : "无通道")
    {
        GroupId = group.Id;
        NodeCount = nodes.Count;
        BarcodeTotal = nodes.Sum(static node => node.BarcodeCount);
        _channels = [.. nodes.SelectMany(node => channelsByNode[node.Id])];
        _runtime = runtime;
        Refresh();
    }

    public Guid GroupId { get; }
    public override bool HasNodes => true;

    /// <summary>覆盖的节点数，含各级子节点。</summary>
    public override int NodeCount { get; }

    /// <summary>覆盖节点的条码数量之和。</summary>
    public override int BarcodeTotal { get; }

    /// <summary>按通道的目标与回读更新状态，按钮按下不算运行。</summary>
    internal override void Refresh()
    {
        if (_runtime is not { } runtime || _channels.Length == 0) return;
        var channels = _channels
            .Select(id => (Phase: runtime.GetPhase(id), TargetOn: runtime[id].Target is { OutputOn: true })).ToHashSet();
        var phases = channels.Select(channel => channel.Phase).ToHashSet();
        var started = channels.All(channel => channel.TargetOn);
        // 先报异常，全部通道一致时才报运行或停止。
        var status =
            phases.Contains(ChannelPhase.Lost) ? "失联" :
            phases.Contains(ChannelPhase.Rejected) ? "被拒绝" :
            phases.Contains(ChannelPhase.Mismatch) ? "不一致" :
            phases.Contains(ChannelPhase.Unknown) ? "无数据" :
            channels.Contains((ChannelPhase.Pending, true)) ? "启动中" :
            phases.Contains(ChannelPhase.Pending) ? "停止中" :
            phases.Count > 1 ? "部分运行" :
            phases.Contains(ChannelPhase.Running) ? "运行中" : "已停止";
        // 只要不能确认全部输出已关闭，就允许停止。
        Show(status, !started, !phases.SetEquals([ChannelPhase.Idle]));
    }

    internal override Task<string?> StartAsync() => Request(outputOn: true);

    internal override Task<string?> StopAsync() => Request(outputOn: false);

    // 只登记目标，结果由回读得出。
    private Task<string?> Request(bool outputOn)
    {
        if (_runtime is null) return Task.FromResult<string?>(null);
        foreach (var id in _channels) _runtime.Request(new ChannelTarget(id, outputOn, Simulation.Setpoints));
        var action = outputOn ? "开始" : "停止";
        AppLog.For("控制台").Information("{Group} {Action}，共 {Count} 个通道", Name, action, _channels.Length);
        AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info,
            outputOn ? "Group.Start" : "Group.Stop", $"{Name} {action}（{_channels.Length} 个通道）", GroupId, Name);
        return Task.FromResult<string?>(null);
    }
}
