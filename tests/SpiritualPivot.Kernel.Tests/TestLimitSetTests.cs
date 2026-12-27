using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>配方上下限的提取与边界判定测试。</summary>
public sealed class TestLimitSetTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
    private static readonly FlowParameterStep Power = new(Guid.CreateVersion7(), "1", FlowFunctions.Power.Code, "上电");
    private static readonly FlowParameterStep Load = new(Guid.CreateVersion7(), "2", FlowFunctions.Load.Code, "拉载");

    [Theory]
    [InlineData(11.39, true)]
    [InlineData(11.40, false)]
    [InlineData(12.00, false)]
    [InlineData(12.60, false)]
    [InlineData(12.61, true)]
    public void BothBoundaries_AreInclusive(double volts, bool fails)
    {
        var limits = Limits(Power, (StepParameters.VoltageMinKey, 11.4), (StepParameters.VoltageMaxKey, 12.6));
        var sample = Sample(true, (Quantity.Voltage, volts));

        var (evaluated, violation) = limits.Evaluate(sample, "满载");

        Assert.True(evaluated);
        Assert.Equal(fails ? new LimitViolation(Quantity.Voltage, volts, 11.4, 12.6, sample.ChannelId, At, "满载") : null, violation);
    }

    [Fact]
    public void SingleSidedAndMultipleQuantities_ReportTheFirstQuantityInFixedOrder()
    {
        var minOnly = Limits(Load, (StepParameters.CurrentMinKey, 0));
        Assert.Equal((true, null), minOnly.Evaluate(Sample(true, (Quantity.Current, 9999))));
        Assert.NotNull(minOnly.Evaluate(Sample(true, (Quantity.Current, -0.1))).Violation);
        var maxOnly = Limits(Load, (StepParameters.CurrentMaxKey, 5));
        Assert.Null(maxOnly.Evaluate(Sample(true, (Quantity.Current, -100))).Violation);

        var both = Limits(Power, (StepParameters.CurrentMaxKey, 5), (StepParameters.VoltageMaxKey, 12));
        Assert.Equal(Quantity.Voltage, both.Evaluate(Sample(true, (Quantity.Current, 6), (Quantity.Voltage, 13))).Violation!.Quantity);
        Assert.Equal(Quantity.Current, both.Evaluate(Sample(true, (Quantity.Current, 6), (Quantity.Voltage, 12))).Violation!.Quantity);
    }

    [Fact]
    public void NothingComparable_IsNotAMeasurement()
    {
        var limits = Limits(Power, (StepParameters.VoltageMaxKey, 12));

        Assert.Equal((false, null), limits.Evaluate(Sample(false, (Quantity.Voltage, 99))));
        Assert.Equal((false, null), limits.Evaluate(Sample(true, (Quantity.Current, 99), (Quantity.Temperature, double.NaN))));
        Assert.Equal((false, null), Limits(Power).Evaluate(Sample(true, (Quantity.Voltage, 99))));
        // 没有输出开关的通道照常判定。
        Assert.True(limits.Evaluate(Sample(null, (Quantity.Voltage, 12))).Evaluated);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFiniteApplicableReading_IsRejected_EvenWhenAnotherOneViolates(double current)
    {
        var limits = Limits(Power, (StepParameters.VoltageMaxKey, 12), (StepParameters.CurrentMaxKey, 5));
        Assert.Throws<ArgumentException>(() => limits.Evaluate(Sample(true, (Quantity.Voltage, 99), (Quantity.Current, current))));
    }

    [Fact]
    public void FromStep_ReadsOnlyTheBoundsOfItsOwnStepAndPack()
    {
        var pack = Pack((Power, [(StepParameters.VoltageKey, 12), (StepParameters.CurrentLimitKey, 3), (StepParameters.VoltageMaxKey, 12.6)]),
            (Load, [(StepParameters.CurrentMinKey, 1)]));

        var power = TestLimitSet.FromStep(pack, Power);
        var load = TestLimitSet.FromStep(pack, Load);
        Assert.Equal((ChannelFunction.DcSupply, ChannelFunction.Load), (power.Function, load.Function));
        Assert.Equal(new QuantityLimit(null, 12.6), Assert.Single(power.Limits).Value);
        Assert.Equal(new KeyValuePair<Quantity, QuantityLimit>(Quantity.Current, new(1, null)), Assert.Single(load.Limits));

        // 步骤没有参数时为空，但功能仍然明确。
        var empty = TestLimitSet.FromStep(Pack((Power, [])), Load);
        Assert.Equal((ChannelFunction.Load, 0), (empty.Function, empty.Limits.Count));
        Assert.Equal(20, TestLimitSet.FromStep(Pack((Power, [(StepParameters.VoltageMaxKey, 20)])), Power).Limits[Quantity.Voltage].Max);
    }

    [Fact]
    public void InvalidConfiguration_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => TestLimitSet.FromStep(Pack(), Power with { FunctionCode = FlowFunctions.Plc.Code }));
        Assert.Throws<ArgumentException>(() => Limits(Power, (StepParameters.VoltageMinKey, 13), (StepParameters.VoltageMaxKey, 12)));
        Assert.Throws<ArgumentException>(() => Limits(Power, (StepParameters.VoltageMinKey, -1)));
        Assert.Throws<ArgumentException>(() => Limits(Power, (StepParameters.VoltageMaxKey, 0)));
        Assert.Throws<ArgumentException>(() => Limits(Power, (StepParameters.VoltageMaxKey, double.NaN)));
        Assert.Throws<ArgumentException>(() => new QuantityLimit(null, null));
        Assert.Throws<ArgumentException>(() => new QuantityLimit(double.NaN, 1));
        Assert.Throws<ArgumentException>(() => new QuantityLimit(1, double.PositiveInfinity));
        Assert.Throws<ArgumentException>(() => new QuantityLimit(2, 1));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void QuantityLimitContains_ReturnsFalseForNonFiniteValues(double value)
    {
        Assert.False(new QuantityLimit(0, 10).Contains(value));
        Assert.False(new QuantityLimit(0, null).Contains(value));
        Assert.False(new QuantityLimit(null, 10).Contains(value));
    }

    private static TestLimitSet Limits(FlowParameterStep step, params (string Key, double Value)[] values) =>
        TestLimitSet.FromStep(Pack((step, values)), step);

    private static RecipeParameterPack Pack(params (FlowParameterStep Step, (string Key, double Value)[] Values)[] steps) =>
        new(Guid.CreateVersion7(), "参数1", steps.ToDictionary(item => item.Step.StepId, item =>
            (IReadOnlyDictionary<string, StepParamValue>)item.Values.ToDictionary(pair => pair.Key, pair => StepParamValue.FromNumber(pair.Value))));

    private static ChannelSample Sample(bool? outputOn, params (Quantity Quantity, double Value)[] values) =>
        new(Guid.CreateVersion7(), At, outputOn, values.ToDictionary(pair => pair.Quantity, pair => pair.Value));
}
