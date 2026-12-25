using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>一类参数，分区域显示并设置点位。</summary>
public sealed class ParameterSectionViewModel : INotifyPropertyChanged
{
    private readonly TopologyPageViewModel _topology;
    private readonly ConnectionPageViewModel _connections;
    private readonly PointSender _sender;
    private readonly Func<TopologyEditor, IEnumerable<(string Name, IEnumerable<PlcPoint> Points)>> _find;
    private readonly ParameterMonitor _monitor;
    private bool _isVisible;

    /// <param name="find">这类参数有哪些区域和点位。</param>
    internal ParameterSectionViewModel(TopologyPageViewModel topology, ConnectionPageViewModel connections, PointSender sender,
        string label, string emptyText, string emptyAction,
        Func<TopologyEditor, IEnumerable<(string Name, IEnumerable<PlcPoint> Points)>> find)
    {
        (_topology, _connections, _sender, _find) = (topology, connections, sender, find);
        (Label, EmptyText, EmptyAction) = (label, emptyText, emptyAction);
        _monitor = new ParameterMonitor(connections, label, status =>
        {
            Status = status;
            Notify(nameof(Status), nameof(HasStatus));
        });
    }

    public string Label { get; }
    public string EmptyText { get; }
    public string EmptyAction { get; }
    public IReadOnlyList<ParameterRegion> Regions { get; private set; } = [];
    public bool HasRegions => Regions.Count > 0;

    /// <summary>读取出错的原因，正常时为空。</summary>
    public string? Status { get; private set; }
    public bool HasStatus => Status is not null;

    /// <summary>显示时才读取。</summary>
    internal void SetVisible(bool visible)
    {
        _isVisible = visible;
        if (visible) StartReading();
        else _monitor.Stop();
    }

    /// <summary>重新列出点位，含未保存的修改。</summary>
    internal void Reload()
    {
        Regions = _topology.Editor is { } editor ? ReadRegions(editor) : [];
        Notify(nameof(Regions), nameof(HasRegions));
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

    private ParameterRegion[] ReadRegions(TopologyEditor editor)
    {
        // 缺少驱动时不能下发。
        var ready = editor.GetDevices().Where(device => _connections.Drivers.AreasOf(device).Count > 0)
            .Select(device => device.Id).ToHashSet();
        return [.. _find(editor).Select(region => new ParameterRegion(region.Name,
            [.. region.Points.Select(point => new PointItem(point, ready.Contains(point.DeviceId), _sender.Allows(point)))]))];
    }

    private void StartReading() => _monitor.Start([.. Regions.SelectMany(region => region.Points)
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

/// <summary>参数的一片区域，如一个温区或一台 PLC。</summary>
/// <param name="Points">区域内的点位，按点位表的顺序。</param>
public sealed record ParameterRegion(string Name, IReadOnlyList<PointItem> Points);
