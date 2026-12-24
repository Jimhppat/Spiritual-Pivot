using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>温区参数，显示并设置绑定到温区的点位。</summary>
public sealed class ZoneParameterViewModel : INotifyPropertyChanged
{
    private readonly TopologyPageViewModel _topology;
    private readonly ConnectionPageViewModel _connections;
    private readonly ZoneMonitor _monitor;
    private readonly PointSender _sender;
    private bool _isVisible;

    internal ZoneParameterViewModel(TopologyPageViewModel topology, ConnectionPageViewModel connections)
    {
        (_topology, _connections, _sender) = (topology, connections, new PointSender(connections));
        _monitor = new ZoneMonitor(connections, status =>
        {
            Status = status;
            Notify(nameof(Status), nameof(HasStatus));
        });
    }

    public IReadOnlyList<ZoneParameterItem> Zones { get; private set; } = [];
    public bool HasZones => Zones.Count > 0;

    /// <summary>读取出错的原因，正常时为空。</summary>
    public string? Status { get; private set; }
    public bool HasStatus => Status is not null;

    /// <summary>页面显示时才读取。</summary>
    internal void SetVisible(bool visible)
    {
        _isVisible = visible;
        if (visible) StartReading();
        else _monitor.Stop();
    }

    /// <summary>重新读取温区和绑定，含未保存的修改。</summary>
    public void Reload()
    {
        var editor = _topology.Editor;
        var points = editor?.GetDevices().SelectMany(device =>
        {
            var canFill = _connections.Drivers.AreasOf(device).Count > 0;
            return editor.GetPoints(device.Id).Where(point => point.ZoneId is not null).Select(point => new PointItem(point, canFill));
        }).ToLookup(item => item.Point.ZoneId);
        Zones = [.. editor?.GetGroups(NodeGroupKind.TemperatureZone)
            .Select(zone => new ZoneParameterItem(zone.Name, [.. points![zone.Id]])) ?? []];
        Notify(nameof(Zones), nameof(HasZones));
        if (_isVisible) StartReading();
    }

    /// <summary>立即下发，不再确认。</summary>
    /// <returns>没有成功的原因，成功时为空。</returns>
    internal async Task<string?> SendAsync(PointItem item, PointPreset command)
    {
        if (!item.CanSend || !item.IsIdle || DeviceOf(item) is not { } device) return null;
        item.IsIdle = false;
        try
        {
            var (confirmed, text) = await _sender.SendAsync(device, item.Point, command);
            if (!confirmed) return text;
            item.Value = command.Name;
            return null;
        }
        finally { item.IsIdle = true; }
    }

    private void StartReading() => _monitor.Start([.. Zones.SelectMany(zone => zone.Points)
        .GroupBy(DeviceOf).Where(group => group.Key is not null)
        .Select(group => (group.Key!, (IReadOnlyList<PointItem>)[.. group]))]);

    private DeviceDefinition? DeviceOf(PointItem item) =>
        _topology.Editor?.GetDevices().FirstOrDefault(device => device.Id == item.Point.DeviceId);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}

/// <summary>一个温区。</summary>
/// <param name="Points">绑定的点位，按点位表的顺序。</param>
public sealed record ZoneParameterItem(string Name, IReadOnlyList<PointItem> Points);
