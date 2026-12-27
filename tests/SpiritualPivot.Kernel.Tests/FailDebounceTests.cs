using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>连续不良时间与次数的防抖测试，时间单位为秒。</summary>
public sealed class FailDebounceTests
{
    private const double Bad = 13;
    private const double Good = 12;
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Supply = Guid.CreateVersion7();
    private static readonly Guid Load = Guid.CreateVersion7();
    private static readonly TestLimitSet Limits = CreateLimits(12.6);
    private static readonly TestLimitSet NoLimits = CreateLimits(null);

    [Fact]
    public void SingleViolation_NeverFails_EvenWhenOnePeriodIsEnough()
    {
        var slot = Start(5, 1).EvaluateSample(Sample(0, Bad), Limits);
        Check(slot, ProductState.Testing, 0);
        Assert.Null(slot.Product!.Violation);
        // 容忍的超限也算有效测量。
        Check(slot.CompleteTest(At(100)), ProductState.Pass, 0);
        Check(slot.AbortTest("停止", At(100)), ProductState.Aborted, 0);
        Check(slot.ReportFault("过温", At(100)), ProductState.Aborted, 0);
    }

    [Fact]
    public void PeriodCompletesExactlyAtTheDuration_AndRecoveryJustBeforeClearsIt()
    {
        Check(Feed(Start(5, 3), (0, Bad), (4.999, Bad)), ProductState.Testing, 0);
        Check(Feed(Start(5, 3), (0, Bad), (5, Bad)), ProductState.Testing, 1);
        Check(Feed(Start(5, 3), (0, Bad), (4.999, Good), (5, Bad), (9.999, Bad)), ProductState.Testing, 0);
        Check(Feed(Start(5, 1), (0, Bad), (4.999, Good), (5, Bad), (10, Bad)), ProductState.Fail, 1);
    }

    [Fact]
    public void DefaultPolicy_FailsASustainedViolationAtFifteenSeconds()
    {
        var slot = Start();
        for (var second = 0; second < 15; second++)
        {
            slot = slot.EvaluateSample(Sample(second, Bad), Limits);
            Check(slot, ProductState.Testing, second / 5);
        }

        slot = slot.EvaluateSample(Sample(15, 14), Limits, "满载");
        Check(slot, ProductState.Fail, 3);
        Assert.Equal(new LimitViolation(Quantity.Voltage, 14, null, 12.6, Supply, At(15), "满载"), slot.Product!.Violation);
        Assert.Equal((ProductPositionState.Testing, null), (slot.State, slot.Product.EndedAt));

        ProductSlot[] later = [slot.EvaluateSample(Sample(20, Good), Limits), slot.CompleteTest(At(20)),
            slot.AbortTest("停止", At(20)), slot.ReportFault("过温", At(20))];
        Assert.All(later, item => Assert.Equal((ProductState.Fail, slot.Product.Violation), (item.Product!.State, item.Product.Violation)));
    }

    [Fact]
    public void CompletedPeriods_SurviveRecovery_AndAddUp()
    {
        var slot = Feed(Start(), (0, Bad), (5, Bad), (6, Good), (20, Bad));
        Check(slot, ProductState.Testing, 1);
        slot = Feed(slot, (25, Bad));
        Check(slot, ProductState.Testing, 2);
        Check(slot.CompleteTest(At(26)), ProductState.Pass, 2);
        Check(Feed(slot, (30, Bad)), ProductState.Fail, 3);
    }

    [Fact]
    public void LongSamplingGap_EarnsOnlyOnePeriod_AndDiscardsTheExcess()
    {
        var slot = Feed(Start(), (0, Bad), (29, Bad));
        Check(slot, ProductState.Testing, 1);
        Check(Feed(slot, (33.999, Bad)), ProductState.Testing, 1);
        Check(Feed(slot, (34, Bad)), ProductState.Testing, 2);
    }

    [Fact]
    public void Channels_CountSeparately_AndNeverAddTogether()
    {
        var both = Start();
        foreach (var second in new[] { 0, 5, 10 })
            both = Feed(both.EvaluateSample(Sample(second, Bad, Load), Limits), (second, Bad));
        Check(both, ProductState.Testing, 2);
        Check(both.EvaluateSample(Sample(15, Bad, Load), Limits), ProductState.Fail, 3);

        // 电源 2 次、负载 1 次，仍按 2 次算。
        var mixed = Feed(Start(), (0, Bad), (5, Bad), (10, Bad), (11, Good));
        foreach (var second in new[] { 20, 25 }) mixed = mixed.EvaluateSample(Sample(second, Bad, Load), Limits);
        Check(mixed, ProductState.Testing, 2);
    }

    [Fact]
    public void HealthySibling_DoesNotTouchTheOtherChannel_AndMayArriveOutOfOrder()
    {
        var slot = Feed(Start(5, 1), (3, Bad)).EvaluateSample(Sample(1, Good, Load), Limits);
        slot = slot.EvaluateSample(Sample(7, Good, Load), Limits);
        Check(Feed(slot, (8, Bad)), ProductState.Fail, 1);
        // 结束时间不能早于任一通道的最后读数。
        Assert.Throws<ArgumentOutOfRangeException>(() => slot.CompleteTest(At(6)));
        Check(slot.CompleteTest(At(7)), ProductState.Pass, 0);
    }

    [Fact]
    public void OutputOff_ClearsOnlyTheUnfinishedPeriod()
    {
        var slot = Feed(Start(5, 1), (0, Bad)).EvaluateSample(Sample(2, Bad, outputOn: false), Limits);
        slot = Feed(slot, (602, Bad), (606.999, Bad));
        Check(slot, ProductState.Testing, 0);
        Check(Feed(slot, (607, Bad)), ProductState.Fail, 1);

        // 关断时即使已超过时长，也不补记这一轮。
        var late = Feed(Start(5, 2), (0, Bad), (5, Bad)).EvaluateSample(Sample(60, Bad, outputOn: false), Limits);
        Check(late, ProductState.Testing, 1);
        Check(Feed(late, (61, Bad)), ProductState.Testing, 1);
        Check(Feed(late, (61, Bad), (66, Bad)), ProductState.Fail, 2);
    }

    [Fact]
    public void MissingReadingOrLimits_KeepTheStreak_ButEarnNothing()
    {
        var slot = Feed(Start(5, 1), (0, Bad));
        slot = slot.EvaluateSample(new ChannelSample(Supply, At(6), true, new Dictionary<Quantity, double>()), Limits);
        slot = slot.EvaluateSample(Sample(7, Bad), NoLimits);
        Check(slot, ProductState.Testing, 0);
        Check(Feed(slot, (8, Bad)), ProductState.Fail, 1);

        // 没有输出开关的通道照常计时。
        var unswitched = Start(5, 1).EvaluateSample(Sample(0, Bad, outputOn: null), Limits);
        Check(unswitched.EvaluateSample(Sample(5, Bad, outputOn: null), Limits), ProductState.Fail, 1);
    }

    [Fact]
    public void DifferentQuantitiesOnOneChannel_ContinueTheSameStreak()
    {
        var limits = CreateLimits(12.6, maxCurrent: 5);
        var slot = Start(5, 1).EvaluateSample(Sample(0, Bad), limits);
        var current = new ChannelSample(Supply, At(5), true, new Dictionary<Quantity, double> { [Quantity.Voltage] = Good, [Quantity.Current] = 6 });
        Assert.Equal(Quantity.Current, slot.EvaluateSample(current, limits).Product!.Violation!.Quantity);
    }

    [Fact]
    public void DuplicateStaleOrInvalidSamples_LeaveTheStateUntouched()
    {
        var slot = Feed(Start(5, 2), (0, Bad), (5, Bad));
        Assert.Same(slot, Feed(slot, (5, Good)));
        Assert.Same(slot, Feed(slot, (4, Good)));
        Assert.Throws<ArgumentException>(() => Feed(slot, (6, double.NaN)));
        Check(slot, ProductState.Testing, 1);
        Check(Feed(slot, (10, Bad)), ProductState.Fail, 2);
        Check(slot, ProductState.Testing, 1);
    }

    [Fact]
    public void NextProduct_StartsWithFreshProgress()
    {
        var used = Feed(Start(5, 2), (0, Bad), (5, Bad)).AbortTest("停止", At(6));
        Assert.Equal(1, used.Product!.CompletedFailCount);
        var next = used.Unload().Load(["SN2"], At(7)).StartTest("老化", At(8), new(TimeSpan.FromSeconds(5), 1));
        Check(next, ProductState.Testing, 0);
        Check(Feed(next, (9, Bad)), ProductState.Testing, 0);
    }

    [Fact]
    public void Policy_AcceptsOnlyWholeSecondsAndCountsInRange()
    {
        Assert.Equal((TimeSpan.FromSeconds(5), 3), (FailDebouncePolicy.Default.ContinuousFailDuration, FailDebouncePolicy.Default.ContinuousFailCount));
        foreach (var (seconds, count) in new[] { (1d, 1), (3600d, 100) }) _ = new FailDebouncePolicy(TimeSpan.FromSeconds(seconds), count);
        foreach (var (seconds, count) in new[] { (0d, 1), (-1d, 1), (1.5, 1), (3601d, 1), (1d, 0), (1d, -1), (1d, 101) })
            Assert.Throws<ArgumentOutOfRangeException>(() => new FailDebouncePolicy(TimeSpan.FromSeconds(seconds), count));
    }

    private static ProductSlot Start() => Loaded().StartTest("老化", At(0));

    private static ProductSlot Start(int seconds, int count) => Loaded().StartTest("老化", At(0), new(TimeSpan.FromSeconds(seconds), count));

    private static ProductSlot Loaded() => ProductSlot.Empty(Guid.CreateVersion7()).Load(["SN1"], At(-1));

    private static ProductSlot Feed(ProductSlot slot, params (double Second, double Volts)[] samples) =>
        samples.Aggregate(slot, (current, item) => current.EvaluateSample(Sample(item.Second, item.Volts), Limits));

    private static void Check(ProductSlot slot, ProductState state, int count) =>
        Assert.Equal((state, count), (slot.Product!.State, slot.Product.CompletedFailCount));

    private static DateTimeOffset At(double second) => T0.AddSeconds(second);

    private static ChannelSample Sample(double second, double volts, Guid? channel = null, bool? outputOn = true) =>
        new(channel ?? Supply, At(second), outputOn, new Dictionary<Quantity, double> { [Quantity.Voltage] = volts });

    private static TestLimitSet CreateLimits(double? maxVoltage, double? maxCurrent = null)
    {
        var step = new FlowParameterStep(Guid.CreateVersion7(), "1", FlowFunctions.Power.Code, "上电");
        var values = new Dictionary<string, StepParamValue>();
        if (maxVoltage is { } volts) values[StepParameters.VoltageMaxKey] = StepParamValue.FromNumber(volts);
        if (maxCurrent is { } amps) values[StepParameters.CurrentMaxKey] = StepParamValue.FromNumber(amps);
        return TestLimitSet.FromStep(new(Guid.CreateVersion7(), "参数1",
            new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> { [step.StepId] = values }), step);
    }
}
