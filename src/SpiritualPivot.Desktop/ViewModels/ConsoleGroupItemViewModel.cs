using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制台中的一个控制组。</summary>
public sealed class ConsoleGroupItemViewModel : ConsoleItemViewModel
{
    private readonly ControlPlan _plan;
    private readonly ChannelRuntime? _runtime;

    internal ConsoleGroupItemViewModel(ControlPlan plan, IReadOnlyDictionary<Guid, string> devices, ChannelRuntime? runtime)
        : base(plan.GroupId, plan.Path, plan.Conflict is not null ? "范围冲突" : runtime is null ? "仅预览" : "无通道")
    {
        _plan = plan;
        _runtime = runtime;
        Preview = Describe(plan, devices);
        Refresh();
    }

    public Guid GroupId => _plan.GroupId;
    public override bool HasNodes => true;
    public override string Preview { get; }

    /// <summary>覆盖的节点数，含各级子节点。</summary>
    public override int NodeCount => _plan.NodeCount;

    /// <summary>覆盖节点的条码数量之和。</summary>
    public override int BarcodeTotal => _plan.BarcodeTotal;

    private static string Describe(ControlPlan plan, IReadOnlyDictionary<Guid, string> devices)
    {
        if (plan.Conflict is not null) return plan.Conflict;
        var summary = $"仿真通道 {plan.Channels.Count}　PLC 命令预览 {plan.Commands.Count}";
        if (plan.Commands.Count == 0) return summary + "　未配置组控信号";
        string Address(PlcPoint point) => $"{devices[point.DeviceId]} / {point.Address}";
        return string.Join(Environment.NewLine, plan.Commands.Select(command =>
            $"{command.Scope} → {Address(command.Point)}　启动 {command.Start.Value}　停止 {command.Stop.Value}　" +
            (command.Feedback is { } point ? $"反馈 {Address(point)}" : "未绑定运行反馈")).Prepend(summary));
    }

    /// <summary>按通道的目标与回读更新状态，按钮按下不算运行。</summary>
    internal override void Refresh()
    {
        if (_runtime is not { } runtime || _plan.Channels.Count == 0) return;
        var channels = _plan.Channels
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
        Show(_plan.Conflict is null ? $"仿真 · {status}" : "范围冲突",
            !started && _plan.Conflict is null, !phases.SetEquals([ChannelPhase.Idle]));
    }

    internal override Task<string?> StartAsync() => Request(outputOn: true);

    internal override Task<string?> StopAsync() => Request(outputOn: false);

    // 只登记目标，结果由回读得出。
    private Task<string?> Request(bool outputOn)
    {
        if (_runtime is null) return Task.FromResult<string?>("控制组仅提供离线预览和通道仿真。");
        Simulation.Request(_runtime, _plan, outputOn);
        var action = outputOn ? "开始" : "停止";
        AppLog.For("控制台").Information("{Group} 仿真{Action}，共 {Count} 个通道", Name, action, _plan.Channels.Count);
        AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info,
            outputOn ? "Group.Start" : "Group.Stop", $"{Name} 仿真{action}（{_plan.Channels.Count} 个通道）", GroupId, Name);
        return Task.FromResult<string?>(null);
    }
}
