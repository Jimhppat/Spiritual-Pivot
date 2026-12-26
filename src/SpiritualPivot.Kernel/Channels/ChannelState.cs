namespace SpiritualPivot.Kernel.Channels;

public enum ChannelPhase
{
    /// <summary>尚未收到过数据。</summary>
    Unknown,

    /// <summary>输出关闭，或设备无输出开关。</summary>
    Idle,

    /// <summary>目标已下达，等待回读证实。</summary>
    Pending,

    /// <summary>回读证实输出已打开。</summary>
    Running,

    /// <summary>超时后回读仍与目标不一致。</summary>
    Mismatch,

    /// <summary>当前目标被拒绝。</summary>
    Rejected,

    /// <summary>收发失败或数据过期，状态未知。</summary>
    Lost
}

/// <summary>单通道目标与回读状态。</summary>
public sealed record ChannelState(Guid ChannelId)
{
    public ChannelTarget? Target { get; private init; }
    public DateTimeOffset TargetAt { get; private init; }
    public ChannelReport? Last { get; private init; }
    public ChannelSample? LastSample { get; private init; }
    public ChannelRejected? Rejection { get; private init; }

    /// <summary>断线前是否已由回读证实输出关闭。</summary>
    public bool IsShutdownConfirmed => Target switch
    {
        { OutputOn: true } => false,
        { OutputOn: false } => LastSample is { OutputOn: false } s && s.At > TargetAt,
        null => LastSample is { OutputOn: false or null }
    };

    public ChannelState Request(ChannelTarget target, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.ChannelId != ChannelId) throw new ArgumentException("目标不属于该通道。", nameof(target));
        return this with { Target = target, TargetAt = now, Rejection = null };
    }

    public ChannelState Apply(ChannelReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.ChannelId != ChannelId) throw new ArgumentException("报告不属于该通道。", nameof(report));
        if (report is ChannelRejected rejection)
            return Target is null || rejection.At < TargetAt ? this : this with { Rejection = rejection };
        if (Last is { } last && report.At < last.At) return this;
        return report is ChannelSample sample
            ? this with { Last = sample, LastSample = sample }
            : this with { Last = report };
    }

    /// <summary>按目标下达后的最新有效回读推导阶段。</summary>
    public ChannelPhase GetPhase(DateTimeOffset now, TimeSpan staleAfter, TimeSpan settleWithin)
    {
        if (Last is null) return Target is not null && Rejection is not null ? ChannelPhase.Rejected : ChannelPhase.Unknown;
        if (Last is not ChannelSample sample || now - sample.At > staleAfter) return ChannelPhase.Lost;
        if (Target is null) return sample.OutputOn == true ? ChannelPhase.Running : ChannelPhase.Idle;
        if (Rejection is not null) return ChannelPhase.Rejected;
        if (sample.At > TargetAt && sample.OutputOn == Target.OutputOn)
            return Target.OutputOn ? ChannelPhase.Running : ChannelPhase.Idle;
        return now - TargetAt > settleWithin ? ChannelPhase.Mismatch : ChannelPhase.Pending;
    }
}
