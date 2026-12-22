namespace SpiritualPivot.Kernel.Channels;

/// <summary>通道的物理量。单位固定，换算在驱动内完成。</summary>
public enum Quantity
{
    /// <summary>V</summary>
    Voltage = 1,

    /// <summary>A</summary>
    Current = 2,

    /// <summary>℃</summary>
    Temperature = 3
}

/// <summary>内核 → 硬件：通道应处于的完整状态。新目标直接取代旧目标。</summary>
public sealed record ChannelTarget(Guid ChannelId, bool OutputOn, IReadOnlyDictionary<Quantity, double> Setpoints);

/// <summary>硬件 → 内核：一次收发的结果。At 是这次收发开始的时刻。</summary>
public abstract record ChannelReport
{
    private protected ChannelReport(Guid channelId, DateTimeOffset at) => (ChannelId, At) = (channelId, at);

    public Guid ChannelId { get; }
    public DateTimeOffset At { get; }
}

/// <summary>读到了值。没有开关量的设备 OutputOn 为 null，读不到的物理量不出现在 Values 中。</summary>
public sealed record ChannelSample(Guid ChannelId, DateTimeOffset At, bool? OutputOn,
    IReadOnlyDictionary<Quantity, double> Values) : ChannelReport(ChannelId, At);

/// <summary>这次没有拿到数据，通道的实际状态未知。</summary>
public sealed record ChannelLost(Guid ChannelId, DateTimeOffset At, string Reason) : ChannelReport(ChannelId, At);

/// <summary>目标被明确拒绝，没有执行。</summary>
public sealed record ChannelRejected(Guid ChannelId, DateTimeOffset At, string Reason) : ChannelReport(ChannelId, At);
