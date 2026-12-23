using Avalonia.Threading;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Drivers;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>定时读取点位表页当前显示的点位。</summary>
internal sealed class PointMonitor(ConnectionPageViewModel connections)
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private CancellationTokenSource? _stop;
    private volatile IReadOnlyList<PointItem>? _items;

    public bool IsRunning => _stop is not null;

    public void Stop() => _stop?.Cancel();

    /// <summary>显示的点位换了，正在读的一轮提前结束。</summary>
    public void Restart() => _items = null;

    /// <summary>持续读取直到停止，总线断开时抛出原因。</summary>
    /// <param name="target">每轮开始时取当前的 PLC 和点位。</param>
    /// <param name="changed">状态变化时回报，正常时为空。</param>
    public async Task RunAsync(Func<(DeviceDefinition Device, IReadOnlyList<PointItem> Items)?> target, Action<string?> changed)
    {
        if (IsRunning) return;
        using var stop = _stop = new CancellationTokenSource();
        string? last = null;
        changed(null);
        try
        {
            while (target() is var (device, items))
            {
                var error = await ReadAsync(device, items, stop.Token);
                if (error != last)
                {
                    if (error is null) AppLog.For("连接").Information("模块“{Module}”的点位已恢复读取", device.Name);
                    else AppLog.For("连接").Warning("读取模块“{Module}”的点位失败：{Reason}", device.Name, error);
                    changed(last = error);
                }
                if (ReferenceEquals(_items, items)) await Task.Delay(Interval, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            _stop = null;
        }
    }

    private Task<string?> ReadAsync(DeviceDefinition device, IReadOnlyList<PointItem> items, CancellationToken cancellationToken)
    {
        var service = connections.Service ?? throw new InvalidOperationException("仿真时不能读取 PLC，请先切换到实机。");
        if (!connections.IsSaved(device)) throw new InvalidOperationException("模块有未保存的修改，请先保存项目。");
        var rows = items.ToDictionary(item => item.Point);
        _items = items;
        return PointReader.ReadAsync(service, connections.Drivers, device, [.. rows.Keys], texts =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (cancellationToken.IsCancellationRequested) return;
                foreach (var (point, text) in texts) rows[point].Value = text;
            });
            return ReferenceEquals(_items, items);
        }, cancellationToken);
    }
}
