using System.ComponentModel;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

internal sealed class BarcodeSettingsViewModel : INotifyPropertyChanged
{
    private readonly TopologyPageViewModel _topology;
    private readonly Guid _selectedNodeId;
    private string? _batchCountText;
    private ScopeItem _selectedScope;
    private TypeItem _selectedType;

    public BarcodeSettingsViewModel(TopologyPageViewModel topology)
    {
        _topology = topology;
        _selectedNodeId = topology.SelectedNode?.Id ?? topology.RootId;

        var defaults = topology.BarcodeDefaults;
        Defaults =
        [
            new(NodeType.Cabinet, "柜体", defaults.CabinetCount, Refresh),
            new(NodeType.Layer, "层", defaults.LayerCount, Refresh),
            new(NodeType.Slot, "槽位", defaults.SlotCount, Refresh),
            new(NodeType.Fixture, "治具", defaults.FixtureCount, Refresh),
            new(NodeType.ProductPosition, "产品位", defaults.ProductPositionCount, Refresh)
        ];

        Scopes = topology.SelectedNode is { Type: not NodeType.Project } selected
            ? [
                new(topology.RootId, "整个项目"),
                new(selected.Id, $"当前节点及下级 · {selected.Path}")
            ]
            : [new(topology.RootId, "整个项目")];
        Types =
        [
            new(null, "全部节点"),
            new(NodeType.Cabinet, "柜体"),
            new(NodeType.Layer, "层"),
            new(NodeType.Slot, "槽位"),
            new(NodeType.Fixture, "治具"),
            new(NodeType.ProductPosition, "产品位")
        ];
        _selectedScope = Scopes[^1];
        _selectedType = Types[0];
    }

    public IReadOnlyList<DefaultItem> Defaults { get; }
    public IReadOnlyList<ScopeItem> Scopes { get; }
    public IReadOnlyList<TypeItem> Types { get; }

    public ScopeItem SelectedScope
    {
        get => _selectedScope;
        set
        {
            if (ReferenceEquals(_selectedScope, value)) return;
            _selectedScope = value;
            Refresh();
        }
    }

    public TypeItem SelectedType
    {
        get => _selectedType;
        set
        {
            if (ReferenceEquals(_selectedType, value)) return;
            _selectedType = value;
            Refresh();
        }
    }

    public string? BatchCountText
    {
        get => _batchCountText;
        set
        {
            if (_batchCountText == value) return;
            _batchCountText = value;
            Refresh();
        }
    }

    public int? BatchCount => int.TryParse(BatchCountText, out var count) &&
                              count is >= 0 and <= TopologyTree.MaxBarcodesPerNode
        ? count : null;

    public bool CanSaveDefaults => TryBuildDefaults() is { } profile &&
                                   profile != _topology.BarcodeDefaults;

    public bool CanApplyBatch => BatchCount.HasValue && AffectedCount > 0;

    public int AffectedCount => _topology.CountBarcodeTargets(
        _selectedScope.NodeId, _selectedType.Type, BatchCount);

    public string DefaultsSummary => TryBuildDefaults() is null
        ? $"请输入 0 到 {TopologyTree.MaxBarcodesPerNode} 之间的整数"
        : CanSaveDefaults ? "默认值有未保存的修改" : "默认值已保存";

    public string BatchSummary => BatchCount is not int count
        ? $"请输入 0 到 {TopologyTree.MaxBarcodesPerNode} 之间的整数"
        : AffectedCount == 0
            ? "没有符合条件的节点"
            : $"将把 {AffectedCount:N0} 个节点设置为 {count} 个条码";

    public event PropertyChangedEventHandler? PropertyChanged;

    internal BarcodeDefaultProfile? TryBuildDefaults()
    {
        var values = new int[Defaults.Count];
        for (var i = 0; i < Defaults.Count; i++)
        {
            if (!int.TryParse(Defaults[i].Input, out var count) ||
                count is < 0 or > TopologyTree.MaxBarcodesPerNode)
                return null;
            values[i] = count;
        }

        return new BarcodeDefaultProfile(values[0], values[1], values[2], values[3], values[4]);
    }

    private void Refresh()
    {
        PropertyChanged?.Invoke(this, new(nameof(BatchCount)));
        PropertyChanged?.Invoke(this, new(nameof(AffectedCount)));
        PropertyChanged?.Invoke(this, new(nameof(CanSaveDefaults)));
        PropertyChanged?.Invoke(this, new(nameof(CanApplyBatch)));
        PropertyChanged?.Invoke(this, new(nameof(DefaultsSummary)));
        PropertyChanged?.Invoke(this, new(nameof(BatchSummary)));
    }

    internal sealed class DefaultItem(
        NodeType type, string label, int value, Action refresh) : INotifyPropertyChanged
    {
        public NodeType Type => type;
        public string Label => label;

        public string Input
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                refresh();
                PropertyChanged?.Invoke(this, new(nameof(Input)));
            }
        } = value.ToString();

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    internal sealed record ScopeItem(Guid NodeId, string Label);

    internal sealed record TypeItem(NodeType? Type, string Label);
}
