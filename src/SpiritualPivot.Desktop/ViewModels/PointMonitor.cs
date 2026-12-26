using Avalonia.Threading;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;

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
            stop.Cancel();
            _stop = null;
        }
    }

    private Task<string?> ReadAsync(DeviceDefinition device, IReadOnlyList<PointItem> items, CancellationToken cancellationToken)
    {
        _items = items;
        return ReadAsync(connections, device, items, () => ReferenceEquals(_items, items), cancellationToken);
    }

    /// <summary>读一轮并更新显示的值。</summary>
    /// <param name="isCurrent">返回 false 时提前结束本轮。</param>
    internal static Task<string?> ReadAsync(ConnectionPageViewModel connections, DeviceDefinition device,
        IReadOnlyList<PointItem> items, Func<bool> isCurrent, CancellationToken cancellationToken)
    {
        var rows = items.ToDictionary(item => item.Point);
        return connections.PointsFor(device).ReadAsync(device, [.. rows.Keys], samples =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (cancellationToken.IsCancellationRequested || !isCurrent()) return;
                foreach (var sample in samples)
                {
                    // 读取途中点位被改过时，不显示旧编号的值。
                    if (rows[sample.Point] is var item && item.Point == sample.Point) item.Value = sample.Text;
                }
            });
            return isCurrent();
        }, cancellationToken);
    }
}
