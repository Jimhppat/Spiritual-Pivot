using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Kernel.Runs;

/// <summary>控制组运行状态，只有自检和老化会打开输出。</summary>
public enum GroupRunState
{
    /// <summary>已选配方，等输出全部确认关闭。</summary>
    Initializing,

    WaitingSelfTest,
    SelfTesting,

    /// <summary>自检全部合格，等人开始老化。</summary>
    WaitingAging,

    Aging,

    /// <summary>输出关闭，计时停住。</summary>
    Paused,

    Completed
}

/// <summary>产品在本轮运行中的状态。</summary>
public enum RunProductState
{
    Initializing,
    Waiting,
    NotScanned,
    NoChannel,
    SelfTesting,
    SelfTestPassed,
    SelfTestFailed,
    Aging,
    Paused,
    Pass,
    Fail,

    /// <summary>老化跑完，但没有可判定的读数。</summary>
    Unjudged,

    Aborted
}

/// <summary>通道的当前阶段、最近采样和异常原因。</summary>
public readonly record struct RunReading(ChannelPhase Phase, ChannelSample? Sample, string? Reason = null)
{
    public bool IsAbnormal => Phase is ChannelPhase.Lost or ChannelPhase.Rejected or ChannelPhase.Mismatch;
}

/// <summary>自检和故障判定用的时间。</summary>
/// <param name="PassAfter">连续合格多久算自检通过。</param>
/// <param name="FailAfter">自检多久还没通过算不良。</param>
/// <param name="FaultAfter">通道异常持续多久算故障。</param>
/// <param name="SettleFor">上电或换参数后多久才判定。</param>
public sealed record GroupRunTiming(TimeSpan PassAfter, TimeSpan FailAfter, TimeSpan FaultAfter, TimeSpan SettleFor)
{
    public static GroupRunTiming Default { get; } =
        new(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3));
}
