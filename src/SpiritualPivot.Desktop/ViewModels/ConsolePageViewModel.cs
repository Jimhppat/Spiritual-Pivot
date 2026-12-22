using System.ComponentModel;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>
/// 控制台的分组列表与操作面板共享选中项，扫码窗口复用条码扫描的会话逻辑。
/// </summary>
public sealed class ConsolePageViewModel : INotifyPropertyChanged
{
    private TopologyProject? _project;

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

    /// <summary>
    /// 读取已保存的项目，列出控制组及各组覆盖的节点数与条码总数。进入控制台或切换项目时调用。
    /// </summary>
    public void Attach(TopologyProject? project)
    {
        // 切回控制台时保留本项目的选择与模拟状态，切换项目时清空。
        var sameProject = ReferenceEquals(_project, project);
        var selectedId = sameProject ? SelectedGroup?.GroupId : null;
        var runningIds = sameProject
            ? Groups.Where(item => item.IsSimulating).Select(item => item.GroupId).ToHashSet()
            : [];
        _project = project;
        if (project is null)
        {
            Groups = [];
        }
        else
        {
            var tree = project.SnapshotTree();
            Groups = project.GetControlGroups()
                .Select(group => new ConsoleGroupItemViewModel(group, group.GetNodes(tree), runningIds.Contains(group.Id)))
                .ToArray();
        }

        Notify(nameof(HasProject), nameof(Groups), nameof(HasGroups), nameof(ShowEmptyGroups));
        SelectedGroup = Groups.FirstOrDefault(item => item.GroupId == selectedId) ?? Groups.FirstOrDefault();
    }

    /// <summary>
    /// 为扫码窗口准备独立的扫描会话视图模型，窗口关闭时释放会话文件。
    /// </summary>
    internal ScanPageViewModel CreateScan()
    {
        var scan = new ScanPageViewModel();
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
    internal ConsoleGroupItemViewModel(ControlGroup group, IReadOnlyList<TopologyNode> nodes, bool wasSimulating)
    {
        GroupId = group.Id;
        Name = group.Name;
        NodeCount = nodes.Count;
        BarcodeTotal = nodes.Sum(static node => node.BarcodeCount);
        IsSimulating = wasSimulating && NodeCount > 0;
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
    public bool CanStart => NodeCount > 0 && !IsSimulating;
    public string SimulationStatus => NodeCount == 0 ? "无节点" : IsSimulating ? "模拟运行中" : "模拟已停止";

    // 仅用于本地演示启停交互，不代表设备反馈，也不写入项目。
    public bool IsSimulating
    {
        get;
        private set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(IsSimulating)));
            PropertyChanged?.Invoke(this, new(nameof(CanStart)));
            PropertyChanged?.Invoke(this, new(nameof(SimulationStatus)));
        }
    }

    internal void StartSimulation()
    {
        if (CanStart) IsSimulating = true;
    }

    internal void StopSimulation() => IsSimulating = false;

    public event PropertyChangedEventHandler? PropertyChanged;
}
