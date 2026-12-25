using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>勾选点位绑定到当前温区。</summary>
public sealed class ZonePointsViewModel(TopologyPageViewModel topology) : INotifyPropertyChanged
{
    private IReadOnlyList<ZonePointRow> _all = [];
    private Guid? _zoneId;

    /// <summary>符合搜索的点位，含全部 PLC。</summary>
    public IReadOnlyList<ZonePointRow> Rows { get; private set; } = [];
    public bool HasRows => Rows.Count > 0;
    public string EmptyText => _all.Count == 0 ? "点位表中暂无点位" : "没有符合的点位";

    public string? Filter
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(Filter));
            ShowRows();
        }
    } = "";

    /// <summary>重新列出点位表中的点位。</summary>
    internal void Reload(Guid? zoneId)
    {
        _all = topology.Editor is { } editor
            ? [.. editor.GetDevices().SelectMany(device => editor.GetPoints(device.Id).Select(point => new ZonePointRow(point, device.Name)))]
            : [];
        Select(zoneId);
        ShowRows();
    }

    internal void Select(Guid? zoneId)
    {
        _zoneId = zoneId;
        var zones = topology.Editor?.GetGroups(NodeGroupKind.TemperatureZone).ToDictionary(zone => zone.Id, zone => zone.Name) ?? [];
        foreach (var row in _all) row.Update(zoneId, zones);
    }

    /// <summary>勾选绑定到当前温区，取消勾选解除绑定。</summary>
    internal void SetBinding(ZonePointRow row, bool include)
    {
        if (topology.Editor is not { } editor || _zoneId is not Guid zoneId) return;
        row.Point = editor.SetPointZone(row.Point, include ? zoneId : null);
        Select(zoneId);
        topology.NotifyEdited();
    }

    private void ShowRows()
    {
        var text = Filter?.Trim() ?? "";
        Rows = text.Length == 0 ? _all : [.. _all.Where(row => row.Contains(text))];
        Notify(nameof(Rows), nameof(HasRows), nameof(EmptyText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}

/// <summary>可以绑定的一个点位。</summary>
public sealed class ZonePointRow(PlcPoint point, string module) : INotifyPropertyChanged
{
    internal PlcPoint Point { get; set; } = point;
    public string Name => Point.Name;
    public string Address => Point.Address;
    public string Module => module;
    public string Access => Point.CanWrite ? PointTable.ReadWrite : PointTable.ReadOnly;
    public bool IsChecked { get; private set; }
    public bool CanToggle { get; private set; }

    /// <summary>已绑定到其他温区时显示它的名称。</summary>
    public string? ZoneTag { get; private set; }
    public bool HasZoneTag => ZoneTag is not null;

    internal void Update(Guid? zoneId, IReadOnlyDictionary<Guid, string> zones)
    {
        CanToggle = zoneId is not null && Point.NodeId is null && Point.ControlGroupId is null;
        IsChecked = zoneId is not null && Point.ZoneId == zoneId;
        ZoneTag = Point.NodeId.HasValue ? "已绑定物理节点" : Point.ControlGroupId.HasValue ? "已绑定控制组"
            : !IsChecked && Point.ZoneId is Guid other ? zones.GetValueOrDefault(other) : null;
        foreach (var name in new[] { nameof(IsChecked), nameof(CanToggle), nameof(ZoneTag), nameof(HasZoneTag) })
            PropertyChanged?.Invoke(this, new(name));
    }

    internal bool Contains(string text) => new[] { Name, Address, Module, ZoneTag ?? "" }
        .Any(value => value.Contains(text, StringComparison.OrdinalIgnoreCase));

    public event PropertyChangedEventHandler? PropertyChanged;
}
