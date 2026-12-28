using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>勾选点位绑定到当前温区或控制组。</summary>
public sealed class ZonePointsViewModel(
    TopologyPageViewModel topology, NodeGroupKind kind = NodeGroupKind.TemperatureZone) : INotifyPropertyChanged
{
    private IReadOnlyList<ZonePointRow> _all = [];
    private Guid? _groupId;
    private bool IsControl => kind == NodeGroupKind.Control;

    /// <summary>符合搜索的点位，含全部 PLC。</summary>
    public IReadOnlyList<ZonePointRow> Rows { get; private set; } = [];
    public bool HasRows => Rows.Count > 0;
    public string EmptyText => _all.Count == 0
        ? (IsControl ? "点位表中暂无启停点位" : "点位表中暂无点位")
        : "没有符合的点位";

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
    internal void Reload(Guid? groupId)
    {
        _all = topology.Editor is { } editor
            ? [.. editor.GetDevices().SelectMany(device => editor.GetPoints(device.Id)
                .Where(point => !IsControl || point.Function == PointFunction.StartStop)
                .Select(point => new ZonePointRow(point, device.Name, IsControl)))]
            : [];
        Select(groupId);
        ShowRows();
    }

    internal void Select(Guid? groupId)
    {
        _groupId = groupId;
        var groups = topology.Editor?.GetGroups(kind).ToDictionary(group => group.Id, group => group.Name) ?? [];
        foreach (var row in _all) row.Update(groupId, groups);
    }

    /// <summary>勾选绑定到当前分组，取消勾选解除绑定。</summary>
    internal void SetBinding(ZonePointRow row, bool include)
    {
        if (topology.Editor is not { } editor || _groupId is not Guid groupId) return;
        if (!IsControl)
        {
            row.Point = editor.SetPointZone(row.Point, include ? groupId : null);
        }
        else if (!include)
        {
            row.Point = editor.SetPointOwner(row.Point, null, PointRole.None);
        }
        else
        {
            var code = PickAvailableContactorCode(groupId, row.SelectedRoleIndex);
            var role = PointBindings.RoleForContactor(PointOwnerKind.Control, code);
            row.Point = editor.SetPointOwner(row.Point, new(PointOwnerKind.Control, groupId), role);
        }

        Select(groupId);
        topology.NotifyEdited();
    }

    /// <summary>修改已绑定控制组点位的接触器类型。</summary>
    internal void SetContactorRole(ZonePointRow row, int roleIndex)
    {
        if (!IsControl || topology.Editor is not { } editor || _groupId is not Guid groupId) return;
        if (row.Point.ControlGroupId != groupId || roleIndex < 0 || roleIndex >= PlcContactorTypes.All.Count) return;
        var role = PointBindings.RoleForContactor(PointOwnerKind.Control, PlcContactorTypes.All[roleIndex].Code);
        if (row.Point.Role == role) return;
        row.Point = editor.SetPointOwner(row.Point, new(PointOwnerKind.Control, groupId), role);
        Select(groupId);
        topology.NotifyEdited();
    }

    private string PickAvailableContactorCode(Guid groupId, int fallbackIndex)
    {
        var used = _all.Where(item => item.Point.ControlGroupId == groupId)
            .Select(item => PointBindings.ContactorCodeOf(item.Point.Role))
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        return PlcContactorTypes.All.FirstOrDefault(ct => !used.Contains(ct.Code))?.Code
            ?? PlcContactorTypes.All[Math.Clamp(fallbackIndex, 0, PlcContactorTypes.All.Count - 1)].Code;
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
public sealed class ZonePointRow(PlcPoint point, string module, bool showRolePicker = false) : INotifyPropertyChanged
{
    private static readonly IReadOnlyList<string> ContactorLabels =
        [.. PlcContactorTypes.All.Select(ct => ct.Label)];

    internal PlcPoint Point { get; set; } = point;
    public string Name => Point.Name;
    public string Address => Point.Address;
    public string Module => module;
    public string Access => Point.CanWrite ? PointTable.ReadWrite : PointTable.ReadOnly;
    public bool ShowRolePicker => showRolePicker;
    public IReadOnlyList<string> RoleChoices => ContactorLabels;
    public int SelectedRoleIndex { get; private set; }
    public bool CanEditRole => showRolePicker && IsChecked;
    public bool IsChecked { get; private set; }
    public bool CanToggle { get; private set; }

    /// <summary>已绑定到其他分组或节点时显示标记。</summary>
    public string? ZoneTag { get; private set; }
    public bool HasZoneTag => ZoneTag is not null;

    internal void Update(Guid? groupId, IReadOnlyDictionary<Guid, string> groups)
    {
        bool nextChecked, nextToggle;
        string? nextTag;
        var nextRoleIndex = SelectedRoleIndex;
        if (showRolePicker)
        {
            nextChecked = groupId is not null && Point.ControlGroupId == groupId;
            nextToggle = groupId is not null && (Point.Owner is null || Point.ControlGroupId == groupId);
            nextTag = Point.NodeId.HasValue ? "已绑定物理节点"
                : Point.ZoneId.HasValue ? "已绑定温区"
                : !nextChecked && Point.ControlGroupId is Guid other ? groups.GetValueOrDefault(other) : null;
            nextRoleIndex = IndexOfRole(Point.Role);
        }
        else
        {
            nextToggle = groupId is not null && Point.NodeId is null && Point.ControlGroupId is null;
            nextChecked = groupId is not null && Point.ZoneId == groupId;
            nextTag = Point.NodeId.HasValue ? "已绑定物理节点" : Point.ControlGroupId.HasValue ? "已绑定控制组"
                : !nextChecked && Point.ZoneId is Guid other ? groups.GetValueOrDefault(other) : null;
        }

        var prevChecked = IsChecked;
        var prevToggle = CanToggle;
        var prevEditRole = CanEditRole;
        var prevRoleIndex = SelectedRoleIndex;
        var prevTag = ZoneTag;
        var prevHasTag = HasZoneTag;

        (IsChecked, CanToggle, SelectedRoleIndex, ZoneTag) = (nextChecked, nextToggle, nextRoleIndex, nextTag);
        if (IsChecked != prevChecked) PropertyChanged?.Invoke(this, new(nameof(IsChecked)));
        if (CanToggle != prevToggle) PropertyChanged?.Invoke(this, new(nameof(CanToggle)));
        if (CanEditRole != prevEditRole) PropertyChanged?.Invoke(this, new(nameof(CanEditRole)));
        if (SelectedRoleIndex != prevRoleIndex) PropertyChanged?.Invoke(this, new(nameof(SelectedRoleIndex)));
        if (!string.Equals(ZoneTag, prevTag, StringComparison.Ordinal)) PropertyChanged?.Invoke(this, new(nameof(ZoneTag)));
        if (HasZoneTag != prevHasTag) PropertyChanged?.Invoke(this, new(nameof(HasZoneTag)));
    }

    internal bool Contains(string text) =>
        Name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Address.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Module.Contains(text, StringComparison.OrdinalIgnoreCase)
        || (ZoneTag?.Contains(text, StringComparison.OrdinalIgnoreCase) == true);

    private static int IndexOfRole(PointRole role)
    {
        var code = PointBindings.ContactorCodeOf(role);
        if (code is null) return -1;
        for (var i = 0; i < PlcContactorTypes.All.Count; i++)
            if (PlcContactorTypes.All[i].Code == code) return i;
        return -1;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
