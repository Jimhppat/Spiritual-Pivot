using System.ComponentModel;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>温区参数，温区来自逻辑分区。</summary>
public sealed class ZoneParameterViewModel(TopologyPageViewModel topology) : INotifyPropertyChanged
{
    public IReadOnlyList<ZoneParameterItem> Zones { get; private set; } = [];
    public bool HasZones => Zones.Count > 0;

    /// <summary>重新读取温区，含未保存的修改。</summary>
    public void Reload()
    {
        Zones = topology.Editor is { } editor
            ? [.. editor.GetGroups(NodeGroupKind.TemperatureZone).Select(zone => new ZoneParameterItem(zone.Name, []))]
            : [];
        PropertyChanged?.Invoke(this, new(nameof(Zones)));
        PropertyChanged?.Invoke(this, new(nameof(HasZones)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>一个温区。</summary>
/// <param name="Points">绑定的点位，绑定功能完成前为空。</param>
public sealed record ZoneParameterItem(string Name, IReadOnlyList<PointItem> Points);
