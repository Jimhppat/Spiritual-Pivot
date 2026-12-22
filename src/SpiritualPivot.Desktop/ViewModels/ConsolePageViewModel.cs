using System.ComponentModel;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>
/// 控制台：列出已保存项目中的控制组，按组扫码。扫码窗口复用条码扫描的会话逻辑。
/// </summary>
public sealed class ConsolePageViewModel : INotifyPropertyChanged
{
    private TopologyProject? _project;

    public bool HasProject => _project is not null;
    public IReadOnlyList<ConsoleGroupItemViewModel> Groups { get; private set; } = [];
    public bool HasGroups => Groups.Count > 0;
    public bool ShowEmptyGroups => HasProject && !HasGroups;

    /// <summary>
    /// 读取已保存的项目，列出控制组及各组覆盖的节点数与条码总数。进入控制台或切换项目时调用。
    /// </summary>
    public void Attach(TopologyProject? project)
    {
        _project = project;
        if (project is null)
        {
            Groups = [];
        }
        else
        {
            var tree = project.SnapshotTree();
            Groups = project.GetControlGroups()
                .Select(group => new ConsoleGroupItemViewModel(group, group.GetNodes(tree)))
                .ToArray();
        }

        Notify(nameof(HasProject), nameof(Groups), nameof(HasGroups), nameof(ShowEmptyGroups));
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

public sealed class ConsoleGroupItemViewModel
{
    internal ConsoleGroupItemViewModel(ControlGroup group, IReadOnlyList<TopologyNode> nodes)
    {
        GroupId = group.Id;
        Name = group.Name;
        NodeCount = nodes.Count;
        BarcodeTotal = nodes.Sum(static node => node.BarcodeCount);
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
}
