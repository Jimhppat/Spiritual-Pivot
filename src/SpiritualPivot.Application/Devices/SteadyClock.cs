using System.Diagnostics;

namespace SpiritualPivot.Application.Devices;

/// <summary>基于单调计时器的稳定 UTC 时钟。</summary>
public static class SteadyClock
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UtcNow;
    private static readonly long Origin = Stopwatch.GetTimestamp();

    public static DateTimeOffset UtcNow => Start + Stopwatch.GetElapsedTime(Origin);
}
