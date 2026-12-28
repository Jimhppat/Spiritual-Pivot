using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>定时读取一类参数，每台 PLC 各读各的。</summary>
/// <param name="label">参数的类别，用于日志。</param>
/// <param name="report">读取状态变化时回报，正常时为空。</param>
internal sealed class ParameterMonitor(ConnectionPageViewModel connections, string label, Action<string?> report) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private readonly Dictionary<Guid, string> _errors = [];
    private IReadOnlyList<(DeviceDefinition Device, IReadOnlyList<PointItem> Items)> _groups = [];
    private CancellationTokenSource? _stop;
    private int _generation;

    /// <summary>换成新的点位重新开始。</summary>
    public void Start(IReadOnlyList<(DeviceDefinition Device, IReadOnlyList<PointItem> Items)> groups)
    {
        Stop();
        if (groups.Count == 0) return;
        _groups = groups;
        var stop = _stop = new CancellationTokenSource();
        var gen = _generation;
        int[] remaining = [groups.Count];
        foreach (var (device, items) in groups) _ = WatchAsync(device, items, stop, gen, remaining);
    }

    public void Stop()
    {
        _generation++;
        _stop?.Cancel();
        _stop = null;
        foreach (var (_, items) in _groups) Clear(items);
        _groups = [];
        _errors.Clear();
        report(null);
    }

    public void Dispose() => Stop();

    // 一台 PLC 出错只影响自己的点位，恢复后自动继续。
    private async Task WatchAsync(DeviceDefinition device, IReadOnlyList<PointItem> items,
        CancellationTokenSource stop, int gen, int[] remaining)
    {
        var token = stop.Token;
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
            AppLog.Failure("连接", $"读取模块“{device.Name}”的{label}已停止", ex);
            if (!token.IsCancellationRequested && gen == _generation) Show(device, "读取已停止，详见日志。");
        }
        finally
        {
            if (gen == _generation) Clear(items);
            if (Interlocked.Decrement(ref remaining[0]) == 0) stop.Dispose();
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
        if (error is null) AppLog.For("连接").Information("模块“{Module}”的{Label}已恢复读取", device.Name, label);
        else AppLog.For("连接").Warning("读取模块“{Module}”的{Label}失败：{Reason}", device.Name, label, error);
        Show(device, error);
    }

    private void Show(DeviceDefinition device, string? error)
    {
        if (error is null) _errors.Remove(device.Id);
        else _errors[device.Id] = $"{device.Name}：{error}";
        report(_errors.Count == 0 ? null : string.Join("  ", _errors.Values.Order()));
    }

    private static void Clear(IReadOnlyList<PointItem> items)
    {
        foreach (var item in items) item.Value = null;
    }
}
