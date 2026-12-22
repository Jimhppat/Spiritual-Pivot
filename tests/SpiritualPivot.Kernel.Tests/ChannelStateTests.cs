using SpiritualPivot.Kernel.Channels;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class ChannelStateTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlyDictionary<Quantity, double> None = new Dictionary<Quantity, double>();
    private readonly Guid _id = Guid.CreateVersion7();

    private static DateTimeOffset At(double seconds) => T0.AddSeconds(seconds);
    private ChannelTarget Target(bool on) => new(_id, on, None);
    private ChannelSample Sample(double at, bool? on) => new(_id, At(at), on, None);
    private static ChannelPhase Phase(ChannelState state, double now) =>
        state.GetPhase(At(now), staleAfter: TimeSpan.FromSeconds(5), settleWithin: TimeSpan.FromSeconds(2));

    [Fact]
    public void WithoutTarget_PhaseFollowsTheReading_AndNeverOutlivesIt()
    {
        var state = new ChannelState(_id);
        Assert.Equal(ChannelPhase.Unknown, Phase(state, 0));
        Assert.Equal(ChannelPhase.Idle, Phase(state.Apply(Sample(0, false)), 1));
        Assert.Equal(ChannelPhase.Idle, Phase(state.Apply(Sample(0, null)), 1));

        state = state.Apply(Sample(0, true));
        Assert.Equal(ChannelPhase.Running, Phase(state, 5));
        Assert.Equal(ChannelPhase.Lost, Phase(state, 5.1));
        Assert.Equal(ChannelPhase.Lost, Phase(state.Apply(new ChannelLost(_id, At(1), "超时")), 1));
    }

    [Theory]
    [InlineData(true, ChannelPhase.Running)]
    [InlineData(false, ChannelPhase.Idle)]
    public void Target_IsProvenOnlyByAReadingTakenAfterIt(bool on, ChannelPhase settled)
    {
        var state = new ChannelState(_id).Apply(Sample(1, on)).Request(Target(on), At(1));
        Assert.Equal(ChannelPhase.Pending, Phase(state, 3));
        Assert.Equal(ChannelPhase.Mismatch, Phase(state, 3.1));
        Assert.Equal(settled, Phase(state.Apply(Sample(1.1, on)), 3.1));
        Assert.Equal(ChannelPhase.Mismatch, Phase(state.Apply(Sample(3, !on)), 3.1));
    }

    [Fact]
    public void Rejection_BelongsToTheTargetItAnswers()
    {
        var state = new ChannelState(_id).Apply(Sample(0, false)).Request(Target(true), At(1))
            .Apply(new ChannelRejected(_id, At(1), "超出范围"));
        Assert.Equal(ChannelPhase.Rejected, Phase(state, 1));
        Assert.Equal(At(0), state.Last!.At);

        state = state.Request(Target(false), At(2)).Apply(new ChannelRejected(_id, At(1.5), "迟到"));
        Assert.Null(state.Rejection);
        Assert.Equal(ChannelPhase.Idle, Phase(state.Apply(Sample(2.1, false)), 3));
    }

    [Fact]
    public void OlderReport_NeverReplacesANewerOne_AndForeignDataIsRefused()
    {
        var state = new ChannelState(_id).Apply(Sample(2, true));
        Assert.Same(state, state.Apply(new ChannelLost(_id, At(1), "迟到")));
        Assert.Throws<ArgumentException>(() => state.Apply(new ChannelLost(Guid.CreateVersion7(), At(3), "其他通道")));
        Assert.Throws<ArgumentException>(() => state.Request(new ChannelTarget(Guid.CreateVersion7(), true, None), At(3)));
    }
}
