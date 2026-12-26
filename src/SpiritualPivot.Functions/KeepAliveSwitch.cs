using System.Diagnostics;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Functions;

/// <summary>要定时重复写才能保持的开关。</summary>
public class KeepAliveSwitch : PointSwitch
{
    private readonly PointPreset _off;
    private readonly TimeSpan _period;
    private readonly TimeSpan _limit;
    private readonly Lock _gate = new();
    private CancellationTokenSource? _stop;
    private Task _repeat = Task.CompletedTask;

    /// <param name="off">关闭用的选项，只写一次。</param>
    /// <param name="period">多久重复写一次。</param>
    /// <param name="limit">多久没有写成功就停止重复。</param>
    /// <param name="interval">读取间隔，默认 1 秒。</param>
    /// <exception cref="ArgumentException">点位或参数不适用。</exception>
    public KeepAliveSwitch(IPointAccess access, DeviceDefinition device, PlcPoint point,
        PointPreset off, TimeSpan period, TimeSpan limit, TimeSpan? interval = null) : base(access, device, point, interval)
    {
        if (!Options.Contains(off)) throw new ArgumentException($"点位 {point.Address} 没有选项“{off.Name}”。", nameof(off));
        if (period <= TimeSpan.Zero) throw new ArgumentException("重复间隔应大于 0。", nameof(period));
        if (limit <= period) throw new ArgumentException("失联时限应大于重复间隔。", nameof(limit));
        (_off, _period, _limit) = (off, period, limit);
    }

    /// <summary>停止重复写，由 PLC 超时后自己关闭。</summary>
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync().ConfigureAwait(false);
        await StopAsync().ConfigureAwait(false);
    }

    protected override async Task<PointWriteResult> ApplyAsync(PointPreset option)
    {
        await StopAsync().ConfigureAwait(false);
        var started = Stopwatch.GetTimestamp();
        var result = await WriteAsync(option).ConfigureAwait(false);
        if (result.IsConfirmed && option != _off) Start(option, started);
        return result;
    }

    private void Start(PointPreset option, long confirmed)
    {
        lock (_gate)
        {
            if (IsDisposed) return;
            _stop = new CancellationTokenSource();
            _repeat = RepeatAsync(option, confirmed, _stop.Token);
        }
    }

    // 等正在写的一次结束，之后不会再写。
    private async Task StopAsync()
    {
        CancellationTokenSource? stop;
        Task repeat;
        lock (_gate) (stop, _stop, repeat) = (_stop, null, _repeat);
        using (stop)
        {
            stop?.Cancel();
            await repeat.ConfigureAwait(false);
        }
    }

    /// <param name="confirmed">上次写成功的开始时刻。</param>
    private async Task RepeatAsync(PointPreset option, long confirmed, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_period);
        string? last = null;
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                var (value, error) = await ReadAsync(cancellationToken).ConfigureAwait(false);
                // 已被 PLC 或别处改掉，再写会让设备自己启动。
                if (error is null && value != option)
                {
                    Trace.TraceWarning("[SpiritualPivot] {0}已不是“{1}”，停止定时写入。", Title, option.Name);
                    return;
                }

                if (error is null && !IsLost())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    error = await RenewAsync(option).ConfigureAwait(false);
                    if (error is null) confirmed = Stopwatch.GetTimestamp();
                }

                if (error is not null && IsLost())
                {
                    Show(null);
                    Trace.TraceError("[SpiritualPivot] {0}超过 {1} 秒没有写成功，停止定时写入：{2}", Title, _limit.TotalSeconds, error);
                    return;
                }

                if (error is not null && last is null) Trace.TraceWarning("[SpiritualPivot] {0}定时写入失败：{1}", Title, error);
                else if (error is null && last is not null) Trace.TraceInformation("[SpiritualPivot] {0}已恢复定时写入。", Title);
                last = error;
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException || (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)) { }
        catch (Exception ex)
        {
            Show(null);
            Trace.TraceError("[SpiritualPivot] {0}定时写入已停止：{1}", Title, ex);
        }

        bool IsLost() => Stopwatch.GetElapsedTime(confirmed) >= _limit;
    }

    /// <returns>出错原因，写成功时为空。</returns>
    private async Task<string?> RenewAsync(PointPreset option)
    {
        try
        {
            var result = await WriteAsync(option).ConfigureAwait(false);
            return result.IsConfirmed ? null : result.Message;
        }
        catch (Exception ex) when (ex is (InvalidOperationException and not ObjectDisposedException) or IOException or OperationCanceledException) { return ex.Message; }
    }
}
