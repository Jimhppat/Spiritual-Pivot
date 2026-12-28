using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Functions;

/// <summary>写 ON 确认后，再写 OFF 并确认的开关。</summary>
public sealed class PulseSwitch : PointSwitch
{
    // 只有 OFF 会重试，信号停住比多写一次更危险。
    private const int ReleaseAttempts = 3;

    private readonly PointPreset _on;
    private readonly PointPreset _off;
    private readonly TimeSpan _hold;
    private readonly Lock _gate = new();
    private Task _pulse = Task.CompletedTask;
    private bool _isClosing;

    /// <param name="hold">写 OFF 之前保持多久，默认 0.5 秒。</param>
    /// <param name="interval">读取间隔，默认 1 秒。</param>
    /// <exception cref="ArgumentException">点位没有这两个选项。</exception>
    public PulseSwitch(IPointAccess access, DeviceDefinition device, PlcPoint point,
        PointPreset on, PointPreset off, TimeSpan? hold = null, TimeSpan? interval = null) : base(access, device, point, interval)
    {
        if (on == off || !Options.Contains(on) || !Options.Contains(off))
            throw new ArgumentException($"点位 {point.Address} 需要不同的 ON 和 OFF。", nameof(on));
        var actualHold = hold ?? TimeSpan.FromMilliseconds(500);
        if (actualHold < TimeSpan.Zero) throw new ArgumentException("保持时间不能小于 0。", nameof(hold));
        (_on, _off, _hold) = (on, off, actualHold);
    }

    /// <summary>等 OFF 写完才释放，信号不会停在 ON。</summary>
    public override async ValueTask DisposeAsync()
    {
        Task pulse;
        lock (_gate) (_isClosing, pulse) = (true, _pulse);
        await pulse.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    protected override async Task<PointWriteResult> ApplyAsync(PointPreset option)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_isClosing, this);
            _pulse = done.Task;
        }
        try { return await (option == _on ? PulseAsync() : WriteAsync(option)).ConfigureAwait(false); }
        finally { done.TrySetResult(); }
    }

    private async Task<PointWriteResult> PulseAsync()
    {
        // 已停在 ON 时先关掉，否则 PLC 看不到变化。
        var (current, error) = await ReadAsync(CancellationToken.None).ConfigureAwait(false);
        if (error is not null) throw new InvalidOperationException($"没有下发，读不到点位。{error}");
        if (current == _on && await ReleaseAsync().ConfigureAwait(false) is { } blocked)
            throw new InvalidOperationException($"没有下发，信号停在“{_on.Name}”，写不回“{_off.Name}”。{blocked}");

        PointWriteResult result;
        try { result = await WriteAsync(_on).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException)
        {
            result = new(false, PointReply.Missing, $"不确定有没有执行，请核对设备。{ex.Message}", [], []);
        }

        if (result.Reply is PointReply.NotSent or PointReply.Rejected) return result;
        // 没有确认也可能已经写入，同样要写 OFF。
        await Task.Delay(_hold).ConfigureAwait(false);
        if (await ReleaseAsync().ConfigureAwait(false) is not { } stuck) return result;
        return result with
        {
            IsConfirmed = false,
            Message = $"信号没有写回“{_off.Name}”，可能还停在“{_on.Name}”，请核对设备。{stuck}"
        };
    }

    /// <returns>没有写回的原因，确认后为空。</returns>
    private async Task<string?> ReleaseAsync()
    {
        var error = "";
        for (var attempt = 0; attempt < ReleaseAttempts; attempt++)
        {
            try
            {
                var result = await WriteAsync(_off).ConfigureAwait(false);
                if (result.IsConfirmed) return null;
                error = result.Message;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or OperationCanceledException or TimeoutException) { error = ex.Message; }
        }

        return error;
    }
}
