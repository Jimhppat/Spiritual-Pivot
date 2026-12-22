namespace SpiritualPivot.Kernel.Channels;

public enum ChannelPhase
{
    /// <summary>还没有收到过数据。</summary>
    Unknown,

    /// <summary>输出关闭，或设备没有输出开关。</summary>
    Idle,

    /// <summary>目标已下达，等待回读证实。</summary>
    Pending,

    /// <summary>回读证实输出已打开。设定值是否到位由业务规则另行判断。</summary>
    Running,

    /// <summary>超过等待时间，回读仍与目标不一致。</summary>
    Mismatch,

    /// <summary>当前目标被拒绝。</summary>
    Rejected,

    /// <summary>收发失败或数据过期，实际状态未知。</summary>
    Lost
}

/// <summary>一个通道的目标与回读。纯内存，不读时钟，不涉及 IO。</summary>
public sealed record ChannelState(Guid ChannelId)
{
    public ChannelTarget? Target { get; private init; }
    public DateTimeOffset TargetAt { get; private init; }
    public ChannelReport? Last { get; private init; }
    public ChannelRejected? Rejection { get; private init; }

    public ChannelState Request(ChannelTarget target, DateTimeOffset now)
    {
        if (target.ChannelId != ChannelId) throw new ArgumentException("目标不属于该通道。", nameof(target));
        return this with { Target = target, TargetAt = now, Rejection = null };
    }

    public ChannelState Apply(ChannelReport report)
    {
        if (report.ChannelId != ChannelId) throw new ArgumentException("报告不属于该通道。", nameof(report));
        if (report is ChannelRejected rejection)
            return rejection.At < TargetAt ? this : this with { Rejection = rejection };
        return Last is { } last && report.At < last.At ? this : this with { Last = report };
    }

    /// <summary>只有目标下达之后的回读才能证明目标已生效。过期即失联，不沿用旧值。</summary>
    public ChannelPhase GetPhase(DateTimeOffset now, TimeSpan staleAfter, TimeSpan settleWithin)
    {
        if (Last is null) return ChannelPhase.Unknown;
        if (Last is not ChannelSample sample || now - sample.At > staleAfter) return ChannelPhase.Lost;
        if (Target is null) return sample.OutputOn == true ? ChannelPhase.Running : ChannelPhase.Idle;
        if (Rejection is not null) return ChannelPhase.Rejected;
        if (sample.At > TargetAt && sample.OutputOn == Target.OutputOn)
            return Target.OutputOn ? ChannelPhase.Running : ChannelPhase.Idle;
        return now - TargetAt > settleWithin ? ChannelPhase.Mismatch : ChannelPhase.Pending;
    }
}
