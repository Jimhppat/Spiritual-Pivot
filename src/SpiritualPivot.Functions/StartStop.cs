using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Functions;

/// <summary>启停：开始和停止各写一个选项，怎么保持由开关决定。</summary>
public sealed class StartStop : IAsyncDisposable
{
    private readonly PointSwitch _power;
    private readonly PointPreset _onStart;
    private readonly PointPreset _onStop;

    /// <param name="power">由启停负责释放。</param>
    /// <exception cref="ArgumentException">不是开关的选项，或两个选项相同。</exception>
    public StartStop(PointSwitch power, PointPreset onStart, PointPreset onStop)
    {
        if (!power.Options.Contains(onStart)) throw new ArgumentException($"没有选项“{onStart.Name}”。", nameof(onStart));
        if (!power.Options.Contains(onStop)) throw new ArgumentException($"没有选项“{onStop.Name}”。", nameof(onStop));
        if (onStart == onStop) throw new ArgumentException("开始和停止写的内容不能相同。", nameof(onStop));
        (_power, _onStart, _onStop) = (power, onStart, onStop);
    }

    /// <summary>用功能为“启停”的点位，写一次就保持。</summary>
    /// <exception cref="ArgumentException">点位的功能不是启停。</exception>
    public static StartStop Open(IPointAccess access, DeviceDefinition device, PlcPoint point)
    {
        if (point.Function != PointFunction.StartStop) throw new ArgumentException($"点位 {point.Address} 的功能不是启停。", nameof(point));
        if (PointFunctions.Misfit(point) is { } reason) throw new ArgumentException(reason, nameof(point));
        return new(new LatchingSwitch(access, device, point), PointFunctions.StartOf(point)!, PointFunctions.StopOf(point)!);
    }

    /// <summary>点位的值是开始还是停止，不能确定时为空。</summary>
    public bool? IsStarted => _power.Current is not { } current ? null
        : current == _onStart ? true : current == _onStop ? false : null;

    /// <inheritdoc cref="PointSwitch.SetAsync"/>
    public Task<PointWriteResult> StartAsync() => _power.SetAsync(_onStart);

    /// <inheritdoc cref="PointSwitch.SetAsync"/>
    public Task<PointWriteResult> StopAsync() => _power.SetAsync(_onStop);

    /// <inheritdoc cref="PointSwitch.WatchAsync"/>
    public Task WatchAsync(CancellationToken cancellationToken) => _power.WatchAsync(cancellationToken);

    /// <summary>不再下发，不会停止设备。</summary>
    public ValueTask DisposeAsync() => _power.DisposeAsync();
}
