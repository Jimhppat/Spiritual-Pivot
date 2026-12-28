using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>参数设定页，每类参数一个子页。</summary>
public sealed class ParameterPageViewModel : INotifyPropertyChanged
{
    private static readonly PointFunction[] Kinds =
        [PointFunction.FunctionSetting, PointFunction.TemperatureParameter, PointFunction.TemperatureCompensation];
    private readonly TopologyPageViewModel _topology;
    private bool _isVisible;

    internal ParameterPageViewModel(TopologyPageViewModel topology, ConnectionPageViewModel connections, PointSender sender)
    {
        _topology = topology;
        Sections = [.. Kinds.Select(kind => new ParameterSectionViewModel(topology, connections, sender,
            PointFunctions.TextOf(kind), editor => Find(editor, kind)))];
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

    public int SelectedIndex
    {
        get;
        set
        {
            if (field == value || value < 0 || value >= Sections.Count) return;
            Current.SetVisible(false);
            field = value;
            Current.SetVisible(_isVisible);
            Notify(nameof(SelectedIndex), nameof(Current));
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

    // 绑定了温区的归到温区，其余每台 PLC 一片。
    private static IEnumerable<(string, IEnumerable<PlcPoint>)> Find(TopologyEditor editor, PointFunction kind)
    {
        var devices = editor.GetDevices();
        var zoned = devices.SelectMany(device => editor.GetPoints(device.Id))
            .Where(point => PointFunctions.ParameterOf(point) == kind).ToLookup(point => point.ZoneId);
        var zones = editor.GetLogicalTree(NodeGroupKind.TemperatureZone);
        foreach (var (zone, _) in zones.Ordered)
        {
            // 没有点位的温区只在温度参数中列出。
            if (kind == PointFunction.TemperatureParameter || zoned.Contains(zone.Id)) yield return (zones.PathOf(zone.Id), zoned[zone.Id]);
        }

        var rest = zoned[null].ToLookup(point => point.DeviceId);
        var buses = editor.GetBuses().ToDictionary(bus => bus.Id, bus => bus.Name);
        var names = devices.CountBy(device => device.Name).ToDictionary();
        foreach (var device in devices.Where(device => rest.Contains(device.Id)))
            yield return (names[device.Name] > 1 ? $"{buses[device.BusId]} / {device.Name}" : device.Name, rest[device.Id]);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}
