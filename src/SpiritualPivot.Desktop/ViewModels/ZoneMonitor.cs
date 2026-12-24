using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>定时读取各温区的点位，每台 PLC 各读各的。</summary>
/// <param name="report">读取状态变化时回报，正常时为空。</param>
internal sealed class ZoneMonitor(ConnectionPageViewModel connections, Action<string?> report)
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private readonly SortedDictionary<string, string> _errors = [];
    private CancellationTokenSource? _stop;

    /// <summary>换成新的点位重新开始。</summary>
    public void Start(IReadOnlyList<(DeviceDefinition Device, IReadOnlyList<PointItem> Items)> groups)
    {
        Stop();
        var stop = _stop = new CancellationTokenSource();
        foreach (var (device, items) in groups) _ = WatchAsync(device, items, stop.Token);
    }

    public void Stop()
    {
        _stop?.Cancel();
        _stop = null;
        _errors.Clear();
        report(null);
    }

    // 一台 PLC 出错只影响自己的点位，恢复后自动继续。
    private async Task WatchAsync(DeviceDefinition device, IReadOnlyList<PointItem> items, CancellationToken token)
    {
        string? last = null;
        try
        {
            while (true)
            {
                var error = await ReadAsync(device, items, token);
                token.ThrowIfCancellationRequested();
                if (error != last) Report(device, last = error);
                await Task.Delay(Interval, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            AppLog.Failure("连接", $"读取模块“{device.Name}”的温区点位已停止", ex);
            if (!token.IsCancellationRequested) Show(device, "读取已停止，详见日志。");
        }
        finally
        {
            Clear(items);
        }
    }

    private async Task<string?> ReadAsync(DeviceDefinition device, IReadOnlyList<PointItem> items, CancellationToken token)
    {
        try { return await PointMonitor.ReadAsync(connections, device, items, () => !token.IsCancellationRequested, token); }
        // 总线没有打开、断开、仿真或模块未保存。
        catch (InvalidOperationException ex)
        {
            Clear(items);
            return ex.Message;
        }
    }

    private void Report(DeviceDefinition device, string? error)
    {
        if (error is null) AppLog.For("连接").Information("模块“{Module}”的温区点位已恢复读取", device.Name);
        else AppLog.For("连接").Warning("读取模块“{Module}”的温区点位失败：{Reason}", device.Name, error);
        Show(device, error);
    }

    private void Show(DeviceDefinition device, string? error)
    {
        if (error is null) _errors.Remove(device.Name);
        else _errors[device.Name] = error;
        report(_errors.Count == 0 ? null : string.Join("  ", _errors.Select(item => $"{item.Key}：{item.Value}")));
    }

    private static void Clear(IReadOnlyList<PointItem> items)
    {
        foreach (var item in items) item.Value = null;
    }
}
