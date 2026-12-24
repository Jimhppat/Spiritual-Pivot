using System.ComponentModel;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>逻辑分区页视图模型，切换控制组与温区。</summary>
public sealed class PartitionPageViewModel : INotifyPropertyChanged
{
    public PartitionPageViewModel(TopologyPageViewModel topology)
    {
        Sections =
        [
            new(topology, NodeGroupKind.Control, "分组"),
            new(topology, NodeGroupKind.TemperatureZone, "温区")
        ];
        Labels = [.. Sections.Select(section => section.Label)];
        Current.IsActive = true;
    }

    public IReadOnlyList<NodeGroupSectionViewModel> Sections { get; }
    public IReadOnlyList<string> Labels { get; }
    public NodeGroupSectionViewModel Current => Sections[SelectedIndex];

    public int SelectedIndex
    {
        get;
        set
        {
            if (field == value || value < 0 || value >= Sections.Count) return;
            Current.IsActive = false;
            field = value;
            Current.IsActive = true;
            PropertyChanged?.Invoke(this, new(nameof(SelectedIndex)));
            PropertyChanged?.Invoke(this, new(nameof(Current)));
        }
    }

    public void ShowControlGroups() => SelectedIndex = 0;

    public void ShowTemperatureZones() => SelectedIndex = 1;

    /// <summary>两段一起刷新，切换时保留展开与选择。</summary>
    public void Reload()
    {
        foreach (var section in Sections) section.Reload();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
