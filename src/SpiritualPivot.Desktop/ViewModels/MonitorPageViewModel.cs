using System.ComponentModel;
using SpiritualPivot.Application.Monitoring;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

public sealed class MonitorPageViewModel : INotifyPropertyChanged
{
    private MonitorProjectSnapshot? _snapshot;

    public bool HasProject => _snapshot is not null;
    public bool HasCabinets => Cabinets.Count > 0;
    public bool ShowEmptyCabinetState => HasProject && !HasCabinets;
    public string ProjectName => _snapshot?.ProjectName ?? "未打开项目";

    public IReadOnlyList<MonitorCabinetSnapshot> Cabinets =>
        _snapshot?.Cabinets ?? Array.Empty<MonitorCabinetSnapshot>();

    public IReadOnlyList<string> CabinetNames { get; private set; } = Array.Empty<string>();

    public MonitorCabinetSnapshot? SelectedCabinet =>
        SelectedCabinetIndex >= 0 && SelectedCabinetIndex < Cabinets.Count
            ? Cabinets[SelectedCabinetIndex]
            : null;

    public int SelectedCabinetIndex
    {
        get;
        set
        {
            var clamped = Cabinets.Count == 0
                ? -1
                : Math.Clamp(value, 0, Cabinets.Count - 1);
            if (field == clamped) return;
            field = clamped;
            SelectedProductId = null;
            Notify(nameof(SelectedCabinetIndex), nameof(SelectedCabinet), nameof(SelectedProductId));
        }
    } = -1;

    public Guid? SelectedProductId
    {
        get;
        private set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(SelectedProductId));
        }
    }

    public void Attach(ITopologyProject? project)
    {
        if (project is null)
        {
            LoadTree(null);
            return;
        }

        LoadTree(project.SnapshotTree());
    }

    public void LoadTree(TopologyTree? tree)
    {
        var previousCabinetId = SelectedCabinet?.CabinetId;
        var previousProductId = SelectedProductId;

        _snapshot = tree is null ? null : MonitorProjection.Build(tree);
        CabinetNames = Cabinets.Count == 0
            ? Array.Empty<string>()
            : Cabinets.Select(static c => c.Name).ToArray();

        var nextIndex = -1;
        if (Cabinets.Count > 0)
        {
            nextIndex = 0;
            if (previousCabinetId is Guid id)
            {
                for (var i = 0; i < Cabinets.Count; i++)
                {
                    if (Cabinets[i].CabinetId == id)
                    {
                        nextIndex = i;
                        break;
                    }
                }
            }
        }

        SelectedCabinetIndex = nextIndex;
        SelectedProductId = ContainsProduct(SelectedCabinet, previousProductId) ? previousProductId : null;

        Notify(
            nameof(HasProject),
            nameof(HasCabinets),
            nameof(ShowEmptyCabinetState),
            nameof(ProjectName),
            nameof(Cabinets),
            nameof(CabinetNames),
            nameof(SelectedCabinetIndex),
            nameof(SelectedCabinet),
            nameof(SelectedProductId));
    }

    public void ToggleProductSelection(Guid productId)
    {
        SelectedProductId = SelectedProductId == productId ? null : productId;
    }

    private static bool ContainsProduct(MonitorCabinetSnapshot? cabinet, Guid? productId)
    {
        if (cabinet is null || productId is not Guid id) return false;
        foreach (var layer in cabinet.Layers)
        {
            foreach (var product in layer.Products)
            {
                if (product.NodeId == id) return true;
            }
        }

        return false;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }
}
