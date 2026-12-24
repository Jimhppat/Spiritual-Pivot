using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Functions;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制台视图模型，按启停点位或控制组操作与扫码。</summary>
public sealed class ConsolePageViewModel : INotifyPropertyChanged
{
    private readonly RunModeSwitch _run;
    private readonly ConnectionPageViewModel _connections;
    private TopologyProject? _project;
    private bool _isVisible;

    internal ConsolePageViewModel(RunModeSwitch run, ConnectionPageViewModel connections) =>
        (_run, _connections) = (run, connections);

    public bool HasProject => _project is not null;

    /// <summary>启停点位在前，控制组在后。</summary>
    public IReadOnlyList<ConsoleItemViewModel> Items { get; private set; } = [];
    public bool HasItems => Items.Count > 0;
    public bool ShowEmpty => HasProject && !HasItems;

    public ConsoleItemViewModel? SelectedItem
    {
        get;
        set
        {
            if (field == value) return;
            field?.Watch(visible: false);
            field = value;
            field?.Watch(_isVisible);
            Notify(nameof(SelectedItem));
        }
    }

    /// <summary>页面显示时才读取选中的点位。</summary>
    internal void SetVisible(bool visible)
    {
        _isVisible = visible;
        SelectedItem?.Watch(visible);
    }

    /// <summary>挂载已保存项目并刷新列表。</summary>
    public void Attach(TopologyProject? project)
    {
        // 切回控制台时保留本项目的选择，切换项目时清空。
        var selected = ReferenceEquals(_project, project) ? SelectedItem?.Key : null;
        _project = project;
        foreach (var item in Items) item.Close();
        Items = project is null ? [] : CreateItems(project);
        Notify(nameof(HasProject), nameof(Items), nameof(HasItems), nameof(ShowEmpty));
        SelectedItem = Items.FirstOrDefault(item => item.Key.Equals(selected)) ?? Items.FirstOrDefault();
    }

    /// <summary>定时重算通道失联与运行状态。</summary>
    internal void Refresh()
    {
        foreach (var item in Items) item.Refresh();
    }

    /// <summary>为分组扫码弹窗创建独立扫码视图模型。</summary>
    internal ScanPageViewModel CreateScan()
    {
        var scan = new ScanPageViewModel { IsSimulated = _run.IsSimulating };
        scan.Attach(_project ?? throw new InvalidOperationException("当前没有打开项目。"), scopeNodeId: null);
        return scan;
    }

    private ConsoleItemViewModel[] CreateItems(TopologyProject project)
    {
        var tree = project.SnapshotTree();
        var channels = project.GetChannels().ToLookup(channel => channel.NodeId, channel => channel.Id);
        return
        [
            .. CreatePoints(project),
            .. project.GetControlGroups().Select(group =>
                new ConsoleGroupItemViewModel(group, group.GetNodes(tree), channels, _run.Runtime))
        ];
    }

    private IEnumerable<ConsolePointItemViewModel> CreatePoints(TopologyProject project)
    {
        var devices = project.GetDevices().ToDictionary(device => device.Id);
        var points = project.GetPoints().Where(point => point.Function == PointFunction.StartStop).ToArray();
        var names = points.CountBy(point => point.Name).ToDictionary();
        foreach (var point in points)
        {
            var device = devices[point.DeviceId];
            yield return new(device, point, names[point.Name] > 1 ? $"{device.Name} / {point.Name}" : point.Name,
                _run.IsSimulating ? null : StartStop.Open(_connections.PointsFor(device), device, point));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }
}
