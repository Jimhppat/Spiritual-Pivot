using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>参数设定页，切换温区参数与设备参数。</summary>
public sealed class ParameterPageViewModel : INotifyPropertyChanged
{
    private readonly TopologyPageViewModel _topology;
    private bool _isVisible;

    internal ParameterPageViewModel(TopologyPageViewModel topology, ConnectionPageViewModel connections, PointSender sender)
    {
        _topology = topology;
        Sections =
        [
            new(topology, connections, sender, "温区参数", "当前项目尚未配置温区", "前往逻辑分区", FindZones),
            new(topology, connections, sender, "设备参数", "点位表中暂无设备参数", "前往点位表", FindDevices)
        ];
        Labels = [.. Sections.Select(section => section.Label)];
        topology.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TopologyPageViewModel.IsBusy)) Notify(nameof(IsBusy));
        };
    }

    public bool HasProject => _topology.HasProject;
    public bool IsBusy => _topology.IsBusy;
    public IReadOnlyList<ParameterSectionViewModel> Sections { get; }
    public IReadOnlyList<string> Labels { get; }
    public ParameterSectionViewModel Current => Sections[SelectedIndex];
    public bool IsZones => SelectedIndex == 0;

    public int SelectedIndex
    {
        get;
        set
        {
            if (field == value || value < 0 || value >= Sections.Count) return;
            Current.SetVisible(false);
            field = value;
            Current.SetVisible(_isVisible);
            Notify(nameof(SelectedIndex), nameof(Current), nameof(IsZones));
        }
    }

    /// <summary>页面显示时只读取当前这一类。</summary>
    internal void SetVisible(bool visible)
    {
        _isVisible = visible;
        Current.SetVisible(visible);
    }

    /// <summary>项目、驱动或账号变化后重新列出。</summary>
    internal void Reload()
    {
        foreach (var section in Sections) section.Reload();
        Notify(nameof(HasProject));
    }

    private static IEnumerable<(string, IEnumerable<PlcPoint>)> FindZones(TopologyEditor editor)
    {
        var points = editor.GetDevices().SelectMany(device => editor.GetPoints(device.Id)).ToLookup(point => point.ZoneId);
        return editor.GetGroups(NodeGroupKind.TemperatureZone).Select(zone => (zone.Name, points[zone.Id]));
    }

    // 绑定了温区的点位只在温区参数中显示。
    private static IEnumerable<(string, IEnumerable<PlcPoint>)> FindDevices(TopologyEditor editor)
    {
        var buses = editor.GetBuses().ToDictionary(bus => bus.Id, bus => bus.Name);
        var devices = editor.GetDevices();
        var names = devices.CountBy(device => device.Name).ToDictionary();
        return devices.Select(device => (
                names[device.Name] > 1 ? $"{buses[device.BusId]} / {device.Name}" : device.Name,
                Points: editor.GetPoints(device.Id).Where(point => point is { Function: PointFunction.DeviceParameter, ZoneId: null })))
            .Where(region => region.Points.Any());
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}
