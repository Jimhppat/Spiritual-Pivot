namespace SpiritualPivot.Kernel.Products;

/// <summary>不良防抖：连续超限跑满时长算一次，满次数判不良。</summary>
public sealed record FailDebouncePolicy
{
    public const int MinSeconds = 1;
    public const int MaxSeconds = 3600;
    public const int MinCount = 1;
    public const int MaxCount = 100;

    public FailDebouncePolicy(TimeSpan continuousFailDuration, int continuousFailCount)
    {
        if (continuousFailDuration < TimeSpan.FromSeconds(MinSeconds) || continuousFailDuration > TimeSpan.FromSeconds(MaxSeconds) ||
            continuousFailDuration.Ticks % TimeSpan.TicksPerSecond != 0)
            throw new ArgumentOutOfRangeException(nameof(continuousFailDuration), continuousFailDuration,
                $"连续不良时间必须是 {MinSeconds} 到 {MaxSeconds} 的整数秒。");
        if (continuousFailCount is < MinCount or > MaxCount)
            throw new ArgumentOutOfRangeException(nameof(continuousFailCount), continuousFailCount,
                $"连续不良次数必须是 {MinCount} 到 {MaxCount} 的整数。");
        (ContinuousFailDuration, ContinuousFailCount) = (continuousFailDuration, continuousFailCount);
    }

    public static FailDebouncePolicy Default { get; } = new(TimeSpan.FromSeconds(5), 3);

    public TimeSpan ContinuousFailDuration { get; }
    public int ContinuousFailCount { get; }
}
