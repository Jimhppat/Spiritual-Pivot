using System.ComponentModel;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制台视图模型，按控制组操作与扫码。</summary>
public sealed class ConsolePageViewModel : INotifyPropertyChanged
{
    private readonly RunModeSwitch _run;
    private TopologyProject? _project;

    internal ConsolePageViewModel(RunModeSwitch run) => _run = run;

    public bool HasProject => _project is not null;
    public IReadOnlyList<ConsoleGroupItemViewModel> Groups { get; private set; } = [];
    public bool HasGroups => Groups.Count > 0;
    public bool ShowEmptyGroups => HasProject && !HasGroups;

    public ConsoleGroupItemViewModel? SelectedGroup
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(SelectedGroup));
        }
    }

    /// <summary>挂载已保存项目并刷新控制组列表。</summary>
    public void Attach(TopologyProject? project)
    {
        // 切回控制台时保留本项目的选择，切换项目时清空。
        var selectedId = ReferenceEquals(_project, project) ? SelectedGroup?.GroupId : null;
        _project = project;
        if (project is null)
        {
            Groups = [];
        }
        else
        {
            var tree = project.SnapshotTree();
            var channels = project.GetChannels().ToLookup(channel => channel.NodeId, channel => channel.Id);
            Groups = project.GetControlGroups()
                .Select(group => new ConsoleGroupItemViewModel(group, group.GetNodes(tree), channels, _run.Runtime))
                .ToArray();
        }

        Notify(nameof(HasProject), nameof(Groups), nameof(HasGroups), nameof(ShowEmptyGroups));
        SelectedGroup = Groups.FirstOrDefault(item => item.GroupId == selectedId) ?? Groups.FirstOrDefault();
    }

    /// <summary>定时重算通道失联与组运行状态。</summary>
    internal void Refresh()
    {
        foreach (var group in Groups) group.Refresh();
    }

    /// <summary>为分组扫码弹窗创建独立扫码视图模型。</summary>
    internal ScanPageViewModel CreateScan()
    {
        var scan = new ScanPageViewModel { IsSimulated = _run.IsSimulating };
        scan.Attach(_project ?? throw new InvalidOperationException("当前没有打开项目。"), scopeNodeId: null);
        return scan;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }
}

public sealed class ConsoleGroupItemViewModel : INotifyPropertyChanged
{
    private readonly Guid[] _channels;
    private readonly ChannelRuntime? _runtime;

    internal ConsoleGroupItemViewModel(ControlGroup group, IReadOnlyList<TopologyNode> nodes,
        ILookup<Guid, Guid> channelsByNode, ChannelRuntime? runtime)
    {
        GroupId = group.Id;
        Name = group.Name;
        NodeCount = nodes.Count;
        BarcodeTotal = nodes.Sum(static node => node.BarcodeCount);
        _channels = [.. nodes.SelectMany(node => channelsByNode[node.Id])];
        _runtime = runtime;
        Status = NodeCount == 0 ? "无节点" : _channels.Length == 0 ? "无通道" : "未接入设备";
        Refresh();
    }

    public Guid GroupId { get; }
    public string Name { get; }

    /// <summary>
    /// 组内各子树覆盖的节点数。
    /// </summary>
    public int NodeCount { get; }

    /// <summary>
    /// 覆盖节点的条码数量之和，即扫完这个组需要扫的条码数。
    /// </summary>
    public int BarcodeTotal { get; }

    public bool CanScan => BarcodeTotal > 0;
    public string Status { get; private set; }
    public bool CanStart { get; private set; }

    /// <summary>只要不能确认全部输出已关闭，就允许停止。</summary>
    public bool CanStop { get; private set; }

    /// <summary>按通道的目标与回读更新状态，按钮按下不算运行。</summary>
    internal void Refresh()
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
        var canStop = !phases.SetEquals([ChannelPhase.Idle]);
        if ((Status, CanStart, CanStop) == (status, !started, canStop)) return;

        (Status, CanStart, CanStop) = (status, !started, canStop);
        foreach (var name in (string[])[nameof(Status), nameof(CanStart), nameof(CanStop)])
            PropertyChanged?.Invoke(this, new(name));
    }

    internal void Start() => Request(outputOn: true);

    internal void Stop() => Request(outputOn: false);

    private void Request(bool outputOn)
    {
        if (_runtime is null) return;
        foreach (var id in _channels) _runtime.Request(new ChannelTarget(id, outputOn, Simulation.Setpoints));
        AppLog.For("控制台").Information("{Group} {Action}，共 {Count} 个通道", Name, outputOn ? "开始" : "停止", _channels.Length);
        AppBlackBox.Recorder.Record(
            Kernel.BlackBox.BlackBoxCategory.Operation,
            Kernel.BlackBox.BlackBoxSeverity.Info,
            outputOn ? "Group.Start" : "Group.Stop",
            $"{Name} {(outputOn ? "开始" : "停止")}（{_channels.Length} 个通道）",
            GroupId, Name);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
