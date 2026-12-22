using System.Diagnostics;

namespace SpiritualPivot.Application.Devices;

/// <summary>目标、报告和状态判断共用的时刻。启动后只按计时器推进，修改系统时间不会打乱先后。</summary>
public static class SteadyClock
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UtcNow;
    private static readonly long Origin = Stopwatch.GetTimestamp();

    public static DateTimeOffset UtcNow => Start + Stopwatch.GetElapsedTime(Origin);
}
