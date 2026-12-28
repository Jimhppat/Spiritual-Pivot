using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>产品位与产品两套状态的流转测试。</summary>
public sealed class ProductSlotTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Channel = Guid.CreateVersion7();
    private static readonly TestLimitSet Limits = CreateLimits();
    private static readonly FailDebouncePolicy Quick = new(TimeSpan.FromSeconds(1), 1);
    private static readonly ProductSlot Idle = ProductSlot.Empty(Guid.CreateVersion7());
    private static readonly ProductSlot Standby = Idle.Load(["SN1", "SN2"], At(1));
    private static readonly ProductSlot Testing = Standby.StartTest("老化", At(2), Quick);
    private static readonly ProductSlot Measured = Testing.EvaluateSample(Sample(12, 3), Limits);
    private static readonly ProductSlot Failed = Testing.EvaluateSample(Sample(13, 3), Limits)
        .EvaluateSample(Sample(13, 4), Limits, "满载");

    [Fact]
    public void NormalLifecycle_PassesAndReturnsToEmpty()
    {
        Check(Idle, ProductPositionState.Idle, null);
        Check(Standby, ProductPositionState.Standby, ProductState.Pending);
        Check(Testing, ProductPositionState.Testing, ProductState.Testing);
        Assert.Equal(("老化", At(2), false), (Testing.Product!.RecipeName, Testing.Product.StartedAt, Testing.Product.HasEvaluatedMeasurement));
        Check(Measured, ProductPositionState.Testing, ProductState.Testing);

        var done = Measured.CompleteTest(At(9));
        Check(done, ProductPositionState.Completed, ProductState.Pass);
        Assert.Equal((At(9), null), (done.Product!.EndedAt, done.Product.EndReason));
        Assert.Equal(Idle, done.Unload());
        Assert.Equal(Idle, Standby.Unload());
    }

    [Fact]
    public void CompletingWithoutValidMeasurement_NeverPasses()
    {
        ProductSlot[] unmeasured =
        [
            Testing,
            Testing.EvaluateSample(Sample(12, 3, outputOn: false), Limits),
            Testing.EvaluateSample(new ChannelSample(Channel, At(3), true, new Dictionary<Quantity, double>()), Limits),
            Testing.EvaluateSample(Sample(12, 3), CreateLimits(max: null)),
            // 开始测试之前的读数不算。
            Testing.EvaluateSample(Sample(12, 1), Limits)
        ];
        Assert.Same(Testing, unmeasured[^1]);
        Assert.All(unmeasured, slot =>
        {
            Assert.False(slot.Product!.HasEvaluatedMeasurement);
            var done = slot.CompleteTest(At(9));
            Check(done, ProductPositionState.Completed, ProductState.Aborted);
            Assert.Equal(ProductSlot.NoMeasurementReason, done.Product!.EndReason);
        });
    }

    [Fact]
    public void ReachingTheCount_LatchesFail_WhilePositionKeepsTesting()
    {
        Check(Failed, ProductPositionState.Testing, ProductState.Fail);
        Assert.True(Failed.IsTestActive);
        Assert.Equal((13d, At(4), "满载", null),
            (Failed.Product!.Violation!.MeasuredValue, Failed.Product.Violation.At, Failed.Product.Violation.StageName, Failed.Product.EndedAt));

        Assert.Same(Failed, Failed.EvaluateSample(Sample(12, 5), Limits));
        Assert.Same(Failed, Failed.EvaluateSample(Sample(99, 6), Limits));
        Assert.Throws<InvalidOperationException>(() => Failed.Unload());
        Assert.Throws<InvalidOperationException>(() => Failed.StartTest("老化", At(5)));
        Assert.Throws<InvalidOperationException>(() => Failed.Load(["SN9"], At(5)));
    }

    [Fact]
    public void EveryWayOfEnding_PreservesAnExistingFail()
    {
        var completed = Failed.CompleteTest(At(9));
        var aborted = Failed.AbortTest("人工停止", At(9));
        var faulted = Failed.ReportFault("接触器粘连", At(9));

        Check(completed, ProductPositionState.Completed, ProductState.Fail);
        Check(aborted, ProductPositionState.Completed, ProductState.Fail);
        Check(faulted, ProductPositionState.Fault, ProductState.Fail);
        Assert.Equal([null, "人工停止", "接触器粘连"], new[] { completed, aborted, faulted }.Select(slot => slot.Product!.EndReason));
        Assert.All([completed, aborted, faulted], slot =>
            Assert.Equal((Failed.Product!.Violation, At(9)), (slot.Product!.Violation, slot.Product.EndedAt)));
    }

    [Fact]
    public void Abort_EndsWithoutVerdict_AndTerminalVerdictsIgnoreLaterSamples()
    {
        var aborted = Measured.AbortTest(" 人工停止 ", At(5));
        Check(aborted, ProductPositionState.Completed, ProductState.Aborted);
        Assert.Equal("人工停止", aborted.Product!.EndReason);
        Assert.All([aborted, Measured.CompleteTest(At(5)), Idle, Standby], slot =>
            Assert.Same(slot, slot.EvaluateSample(Sample(99, 6), Limits)));
    }

    [Fact]
    public void Fault_KeepsTheProduct_AndRecoveryReturnsToTheMatchingState()
    {
        var passed = Measured.CompleteTest(At(5));
        (ProductSlot Before, ProductPositionState After, ProductState? Product)[] cases =
        [
            (Idle, ProductPositionState.Idle, null),
            (Standby, ProductPositionState.Standby, ProductState.Pending),
            (Measured, ProductPositionState.Completed, ProductState.Aborted),
            (Failed, ProductPositionState.Completed, ProductState.Fail),
            (passed, ProductPositionState.Completed, ProductState.Pass)
        ];
        foreach (var (before, after, product) in cases)
        {
            var fault = before.ReportFault("过温", At(6));
            Check(fault, ProductPositionState.Fault, product);
            Assert.False(fault.IsTestActive);
            Check(fault.ClearFault(At(7)), after, product);
            if (!before.IsTestActive) Assert.Equal(before, fault.ClearFault(At(7)));
        }
    }

    [Fact]
    public void FaultedPosition_RejectsEveryCommandExceptRecovery_AndKeepsTheFirstReport()
    {
        var fault = Measured.ReportFault("过温", At(6));

        Assert.Same(fault, fault.ReportFault("第二次", At(8)));
        Assert.Throws<InvalidOperationException>(() => fault.CompleteTest(At(8)));
        Assert.Throws<InvalidOperationException>(() => fault.AbortTest("停止", At(8)));
        Assert.Throws<InvalidOperationException>(() => fault.Unload());
        Assert.Throws<InvalidOperationException>(() => fault.StartTest("老化", At(8)));
        Assert.Throws<InvalidOperationException>(() => Idle.ReportFault("过温", At(6)).Load(["SN1"], At(8)));
        Assert.Throws<InvalidOperationException>(() => Standby.ClearFault(At(8)));
        Assert.Equal(("过温", At(6)), (fault.FaultReason, fault.FaultAt));
    }

    [Fact]
    public void IllegalCommands_AreRejectedInEveryOtherState()
    {
        var done = Measured.CompleteTest(At(5));
        Assert.All([Idle, Standby, done], slot =>
        {
            Assert.Throws<InvalidOperationException>(() => slot.CompleteTest(At(9)));
            Assert.Throws<InvalidOperationException>(() => slot.AbortTest("停止", At(9)));
        });
        Assert.All([Idle, Testing, done], slot => Assert.Throws<InvalidOperationException>(() => slot.StartTest("老化", At(9))));
        Assert.All([Standby, Testing, done], slot => Assert.Throws<InvalidOperationException>(() => slot.Load(["SN9"], At(9))));
        Assert.All([Idle, Testing], slot => Assert.Throws<InvalidOperationException>(() => slot.Unload()));
    }

    [Fact]
    public void InvalidArguments_AreRejected_AndBarcodesAreNormalizedCopies()
    {
        string[] source = [" SN1 ", "SN2"];
        var slot = Idle.Load(source, At(1));
        source[0] = "改动";
        Assert.Equal(["SN1", "SN2"], slot.Product!.Barcodes);

        Assert.Throws<ArgumentException>(() => ProductSlot.Empty(Guid.Empty));
        Assert.Throws<ArgumentException>(() => Idle.Load([], At(1)));
        Assert.Throws<ArgumentException>(() => Idle.Load(["SN1", " "], At(1)));
        Assert.Throws<ArgumentException>(() => Idle.Load(["SN1", "SN1 "], At(1)));
        Assert.Throws<ArgumentException>(() => Standby.StartTest(" ", At(2)));
        Assert.Throws<ArgumentException>(() => Testing.AbortTest("", At(3)));
        Assert.Throws<ArgumentException>(() => Testing.ReportFault(" ", At(3)));
        Assert.Throws<ArgumentException>(() => Testing.EvaluateSample(Sample(double.NaN, 3), Limits));
    }

    [Fact]
    public void TimestampsBeforeTheLastChange_AreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Standby.StartTest("老化", At(0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Testing.CompleteTest(At(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Failed.CompleteTest(At(3)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Failed.AbortTest("停止", At(3)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Failed.ReportFault("过温", At(3)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Standby.ReportFault("过温", At(0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Standby.ReportFault("过温", At(6)).ClearFault(At(5)));
    }

    [Fact]
    public void ReportFault_BeforeEndedAt_ThrowsArgumentOutOfRangeException()
    {
        var completed = Idle
            .Load(["SN1"], At(1))
            .StartTest("配方", At(2))
            .EvaluateSample(Sample(12, 3), CreateLimits())
            .CompleteTest(At(10));

        Assert.Throws<ArgumentOutOfRangeException>(() => completed.ReportFault("过温", At(9)));
        Assert.Equal(ProductPositionState.Fault, completed.ReportFault("过温", At(10)).State);
    }

    [Fact]
    public void IncrementalFailCountAndLastEventAt_StayExactAcrossOutOfOrderMultiChannelSamples()
    {
        var chA = Guid.CreateVersion7();
        var chB = Guid.CreateVersion7();
        var policy = new FailDebouncePolicy(TimeSpan.FromSeconds(10), 2);
        var slot = Idle.Load(["SN1"], T0).StartTest("老化", T0.AddSeconds(1), policy);

        // 通道 A 先到达 t=30s（合格），随后通道 B 在更早的 t=15s、t=25s 到达超限，LastEventAt 不得回退。
        slot = slot.EvaluateSample(new(chA, T0.AddSeconds(30), true, new Dictionary<Quantity, double> { [Quantity.Voltage] = 12 }), Limits);
        slot = slot.EvaluateSample(new(chB, T0.AddSeconds(15), true, new Dictionary<Quantity, double> { [Quantity.Voltage] = 13 }), Limits);
        Assert.Equal(0, slot.Product!.CompletedFailCount);
        slot = slot.EvaluateSample(new(chB, T0.AddSeconds(25), true, new Dictionary<Quantity, double> { [Quantity.Voltage] = 13 }), Limits);
        Assert.Equal((ProductState.Testing, 1), (slot.Product!.State, slot.Product.CompletedFailCount));

        // 仍以跨通道最大时间戳 t=30s 为准。
        Assert.Throws<ArgumentOutOfRangeException>(() => slot.CompleteTest(T0.AddSeconds(29)));
        Assert.Equal(ProductState.Pass, slot.CompleteTest(T0.AddSeconds(30)).Product!.State);

        // 通道 B 再完成第二轮防抖后锁存不良且计数递增至 2。
        slot = slot.EvaluateSample(new(chB, T0.AddSeconds(35), true, new Dictionary<Quantity, double> { [Quantity.Voltage] = 13 }), Limits);
        Assert.Equal((ProductState.Fail, 2), (slot.Product!.State, slot.Product.CompletedFailCount));
        Assert.Throws<ArgumentOutOfRangeException>(() => slot.CompleteTest(T0.AddSeconds(34)));
        Assert.Equal(ProductState.Fail, slot.CompleteTest(T0.AddSeconds(35)).Product!.State);
    }

    private static DateTimeOffset At(int minute) => T0.AddMinutes(minute);

    private static void Check(ProductSlot slot, ProductPositionState position, ProductState? product) =>
        Assert.Equal((position, product), (slot.State, slot.Product?.State));

    private static ChannelSample Sample(double volts, int minute, bool outputOn = true) =>
        new(Channel, At(minute), outputOn, new Dictionary<Quantity, double> { [Quantity.Voltage] = volts });

    private static TestLimitSet CreateLimits(double? max = 12.6)
    {
        var step = new FlowParameterStep(Guid.CreateVersion7(), "1", FlowFunctions.Power.Code, "上电");
        var values = new Dictionary<string, StepParamValue>();
        if (max is { } value) values[StepParameters.VoltageMaxKey] = StepParamValue.FromNumber(value);
        return TestLimitSet.FromStep(new(Guid.CreateVersion7(), "参数1",
            new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> { [step.StepId] = values }), step);
    }
}
