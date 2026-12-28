using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Runs;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>控制组自检与老化的切换规则，全部用假时钟。</summary>
public sealed class GroupRunTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly FailDebouncePolicy Quick = new(TimeSpan.FromSeconds(1), 1);

    private readonly Dictionary<Guid, (ChannelPhase Phase, double Volts)> _channels = [];
    private readonly RunProduct _first = Product("A", "SN-A");
    private readonly RunProduct _second = Product("B", "SN-B");
    private double _now;
    private GroupRun _run;

    public GroupRunTests()
    {
        foreach (var channel in _first.Channels.Concat(_second.Channels)) _channels[channel.ChannelId] = (ChannelPhase.Idle, 0);
        _run = GroupRun.Initialize(Guid.CreateVersion7(), [.. _channels.Keys]);
    }

    [Fact]
    public void Initializing_WaitsUntilEveryOutputIsConfirmedOff()
    {
        Set(_first, ChannelPhase.Unknown);
        Tick(1);
        Assert.Equal(GroupRunState.Initializing, _run.State);
        Assert.Equal(RunProductState.Initializing, _run.StateOf(_first.NodeId));

        Set(_first, ChannelPhase.Idle);
        Tick(1);
        Assert.Equal((GroupRunState.WaitingSelfTest, false, true), (_run.State, _run.IsActive, _run.CanStart));
        Assert.Null(_run.Output);
    }

    [Fact]
    public void SelfTest_PassesOnlyAfterFiveContinuousGoodSeconds_ThenPowersOffAndWaits()
    {
        StartSelfTest();
        Assert.NotNull(_run.Output);
        Run(volts: 12);
        Tick(3);
        // 中途超限要重新计时。
        Set(_second, ChannelPhase.Running, 20);
        Tick(1);
        Set(_second, ChannelPhase.Running, 12);
        Tick(1);
        Tick(4);
        Assert.Equal((RunProductState.SelfTestPassed, RunProductState.SelfTesting), States());
        Assert.Equal(GroupRunState.SelfTesting, _run.State);

        Tick(1);
        Assert.Equal((RunProductState.SelfTestPassed, RunProductState.SelfTestPassed), States());
        Assert.Equal(GroupRunState.WaitingAging, _run.State);
        Assert.Null(_run.Output);
        Assert.True(_run.IsActive);
    }

    [Fact]
    public void SelfTest_WithOneFailedProduct_ReturnsToWaiting_AndKeepsTheResult()
    {
        StartSelfTest();
        Run(volts: 12);
        Set(_second, ChannelPhase.Running, 20);
        for (var i = 0; i < 59; i++) Tick(1);
        Assert.Equal(GroupRunState.SelfTesting, _run.State);
        Tick(1);

        Assert.Equal(GroupRunState.WaitingSelfTest, _run.State);
        Assert.Null(_run.Output);
        Assert.Equal((RunProductState.SelfTestPassed, RunProductState.SelfTestFailed), States());
        Assert.Throws<InvalidOperationException>(() => _run.StartAging(At));

        // 再来一轮时重新判定。
        StartSelfTest();
        Assert.Equal((RunProductState.SelfTesting, RunProductState.SelfTesting), States());
    }

    [Fact]
    public void SelfTest_WithoutLimits_OnlyRequiresConfirmedOutput()
    {
        StartSelfTest(RunRecipes.Create(stages: [(1, null, null)]));
        for (var i = 0; i < 10; i++) Tick(1);
        Assert.Equal(GroupRunState.SelfTesting, _run.State);
        Run(volts: 999);
        for (var i = 0; i < 6; i++) Tick(1);
        Assert.Equal(GroupRunState.WaitingAging, _run.State);
    }

    [Fact]
    public void ProductsWithoutBarcodeOrChannel_DoNotTakePart()
    {
        var unscanned = Product("C");
        var noChannel = new RunProduct(Guid.CreateVersion7(), "D", ["SN-D"], []);
        StartSelfTest(products: [_first, unscanned, noChannel]);
        Assert.Equal(_first.Channels, _run.Plan!.PoweredChannels);
        Assert.Equal((RunProductState.NotScanned, RunProductState.NoChannel), (_run.StateOf(unscanned.NodeId), _run.StateOf(noChannel.NodeId)));

        Run(volts: 12);
        for (var i = 0; i < 6; i++) Tick(1);
        Assert.Equal(GroupRunState.WaitingAging, _run.State);

        var error = Assert.Throws<InvalidOperationException>(() => GroupRunPlan.Create(RunRecipes.Create().Recipe, null, [unscanned, noChannel], []));
        Assert.Contains("扫齐条码", error.Message);
    }

    [Fact]
    public void Aging_CountsOnlyRunningTime_FollowsStages_AndCompletes()
    {
        StartAging(RunRecipes.Create(stages: [(10, 11, 13), (10, 23, 25)]));
        var first = _run.Output;
        Assert.Equal((GroupRunState.Aging, TimeSpan.FromSeconds(20)), (_run.State, _run.Remaining));
        for (var i = 0; i < 6; i++) Tick(1);

        _run = _run.Stop(At);
        Assert.Equal(GroupRunState.Paused, _run.State);
        Assert.Null(_run.Output);
        Assert.Equal((RunProductState.Paused, RunProductState.Paused), States());
        Set(_first, ChannelPhase.Idle);
        Set(_second, ChannelPhase.Idle);
        Tick(1000);
        Assert.Equal(TimeSpan.FromSeconds(6), _run.Elapsed);

        _run = _run.StartAging(At);
        Assert.Same(first, _run.Output);
        Run(volts: 12);
        for (var i = 0; i < 4; i++) Tick(1);
        Assert.NotSame(first, _run.Output);
        Run(volts: 24);
        for (var i = 0; i < 9; i++) Tick(1);
        Assert.Equal(GroupRunState.Aging, _run.State);
        Tick(1);
        Assert.Equal((GroupRunState.Completed, TimeSpan.Zero), (_run.State, _run.Remaining));
        Assert.Equal((RunProductState.Pass, RunProductState.Pass), States());
        Assert.False(_run.IsActive);
    }

    [Fact]
    public void Aging_JudgesFailWithDebounce_KeepsRunning_AndIgnoresSettling()
    {
        StartAging(RunRecipes.Create(stages: [(30, 11, 13)]), Quick);
        // 上电后 3 秒内不判定。
        Set(_second, ChannelPhase.Running, 0);
        Tick(1);
        Tick(1);
        Assert.Equal((RunProductState.Aging, RunProductState.Aging), States());
        Set(_second, ChannelPhase.Running, 20);
        for (var i = 0; i < 4; i++) Tick(1);
        Assert.Equal((GroupRunState.Aging, RunProductState.Aging, RunProductState.Fail), (_run.State, States().Item1, States().Item2));

        Set(_second, ChannelPhase.Running, 12);
        for (var i = 0; i < 30; i++) Tick(1);
        Assert.Equal((RunProductState.Pass, RunProductState.Fail), States());
    }

    [Fact]
    public void StoppingTwice_EndsAging_WithoutPassing()
    {
        StartAging(RunRecipes.Create(stages: [(100, 11, 13)]));
        for (var i = 0; i < 10; i++) Tick(1);
        _run = _run.Stop(At).Stop(At);
        Assert.Equal(GroupRunState.Completed, _run.State);
        Assert.Equal((RunProductState.Aborted, RunProductState.Aborted), States());
        Assert.Throws<InvalidOperationException>(() => _run.Stop(At));

        _run = _run.ResetAfterScan(At);
        Assert.Equal((GroupRunState.WaitingSelfTest, RunProductState.Waiting), (_run.State, _run.StateOf(_first.NodeId)));
    }

    [Fact]
    public void AgingWithoutLimits_IsNotCountedAsPass()
    {
        StartAging(RunRecipes.Create(stages: [(5, null, null)]));
        for (var i = 0; i < 6; i++) Tick(1);
        Assert.Equal(GroupRunState.Completed, _run.State);
        Assert.Equal((RunProductState.Unjudged, RunProductState.Unjudged), States());
    }

    [Theory]
    [InlineData(ChannelPhase.Lost, "失联")]
    [InlineData(ChannelPhase.Rejected, "拒绝执行")]
    [InlineData(ChannelPhase.Mismatch, "不一致")]
    public void SustainedFault_StopsSelfTest_AndPausesAging(ChannelPhase phase, string text)
    {
        StartSelfTest();
        Run(volts: 12);
        Set(_second, phase);
        for (var i = 0; i < 5; i++) Tick(1);
        Assert.Equal(GroupRunState.SelfTesting, _run.State);
        Tick(1);
        Assert.Equal(GroupRunState.WaitingSelfTest, _run.State);
        Assert.Contains($"B 的通道", _run.Message);
        Assert.Contains(text, _run.Message);

        StartAging(RunRecipes.Create(stages: [(100, 11, 13)]));
        Assert.Null(_run.Message);
        // 短暂异常恢复后不算故障。
        Set(_first, phase);
        for (var i = 0; i < 4; i++) Tick(1);
        Set(_first, ChannelPhase.Running, 12);
        Tick(1);
        Set(_first, phase);
        for (var i = 0; i < 5; i++) Tick(1);
        Assert.Equal(GroupRunState.Aging, _run.State);
        Tick(1);
        Assert.Equal(GroupRunState.Paused, _run.State);
        Assert.Null(_run.Output);
        Assert.Contains("A 的通道", _run.Message);

        _run = _run.StartAging(At);
        Assert.Equal((GroupRunState.Aging, null), (_run.State, _run.Message));
    }

    [Fact]
    public void StoppingSelfTestOrWaiting_GoesBackToTheStart()
    {
        StartSelfTest();
        _run = _run.Stop(At);
        Assert.Equal((GroupRunState.WaitingSelfTest, RunProductState.Waiting), (_run.State, _run.StateOf(_first.NodeId)));

        StartSelfTest();
        Run(volts: 12);
        for (var i = 0; i < 6; i++) Tick(1);
        Assert.Equal(GroupRunState.WaitingAging, _run.State);
        Assert.Equal(GroupRunState.WaitingSelfTest, _run.Stop(At).State);
    }

    [Fact]
    public void RecipeWithoutUsableSchedule_CannotRun()
    {
        var (recipe, flow) = RunRecipes.Create(stages: []);
        var error = Assert.Throws<InvalidOperationException>(() => GroupRunPlan.Create(recipe, flow, [_first], []));
        Assert.Contains("没有可运行的时序", error.Message);
    }

    private DateTimeOffset At => T0.AddSeconds(_now);

    private static RunProduct Product(string name, params string[] barcodes) =>
        new(Guid.CreateVersion7(), name, barcodes, [new(Guid.CreateVersion7(), ChannelFunction.DcSupply)]);

    private void Set(RunProduct product, ChannelPhase phase, double volts = 0) =>
        _channels[product.Channels[0].ChannelId] = (phase, volts);

    private void Run(double volts)
    {
        Set(_first, ChannelPhase.Running, volts);
        Set(_second, ChannelPhase.Running, volts);
    }

    private void Tick(double seconds)
    {
        _now += seconds;
        _run = _run.Observe(id => new(_channels[id].Phase, new ChannelSample(id, At, _channels[id].Phase == ChannelPhase.Running,
            new Dictionary<Quantity, double> { [Quantity.Voltage] = _channels[id].Volts })), At);
    }

    private void StartSelfTest((Kernel.Recipes.BurnInRecipe Recipe, Kernel.Steps.TestFlow Flow)? source = null, RunProduct[]? products = null)
    {
        Set(_first, ChannelPhase.Idle);
        Set(_second, ChannelPhase.Idle);
        if (_run.State == GroupRunState.Initializing) Tick(1);
        var (recipe, flow) = source ?? RunRecipes.Create();
        _run = _run.StartSelfTest(GroupRunPlan.Create(recipe, flow, products ?? [_first, _second], []), At);
    }

    private void StartAging((Kernel.Recipes.BurnInRecipe, Kernel.Steps.TestFlow) source, FailDebouncePolicy? policy = null)
    {
        StartSelfTest(source);
        Run(volts: 12);
        for (var i = 0; i < 6; i++) Tick(1);
        _run = _run.StartAging(At, policy);
    }

    private (RunProductState, RunProductState) States() => (_run.StateOf(_first.NodeId), _run.StateOf(_second.NodeId));
}
