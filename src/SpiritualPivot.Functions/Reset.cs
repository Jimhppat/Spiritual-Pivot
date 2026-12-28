using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Functions;

/// <summary>复位：写 ON 确认后，再写 OFF 并确认。</summary>
public sealed class Reset : IAsyncDisposable
{
    private readonly PulseSwitch _pulse;
    private readonly PointPreset _signal;

    private Reset(PulseSwitch pulse, PointPreset signal) => (_pulse, _signal) = (pulse, signal);

    /// <param name="hold">写 OFF 之前保持多久，默认 0.5 秒。</param>
    /// <exception cref="ArgumentException">点位的功能不是复位信号，或没有 OFF。</exception>
    public static Reset Open(IPointAccess access, DeviceDefinition device, PlcPoint point, TimeSpan? hold = null)
    {
        if (point.Function != PointFunction.Reset) throw new ArgumentException($"点位 {point.Address} 的功能不是复位信号。", nameof(point));
        if (PointFunctions.Misfit(point) is { } reason) throw new ArgumentException(reason, nameof(point));
        if (PointFunctions.ReleaseOf(point) is not { } off) throw new ArgumentException($"点位 {point.Address} 的点表没有 OFF。", nameof(point));
        var on = PointFunctions.ResetOf(point)!;
        return new(new PulseSwitch(access, device, point, on, off, hold), on);
    }

    /// <summary>复位一次，返回时信号已写回，或说明原因。</summary>
    /// <inheritdoc cref="PointSwitch.SetAsync"/>
    public Task<PointWriteResult> RunAsync() => _pulse.SetAsync(_signal);

    /// <summary>等正在进行的复位写完 OFF。</summary>
    public ValueTask DisposeAsync() => _pulse.DisposeAsync();
}
