using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Runs;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Runs;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Kernel.Topology;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>运行器在真实仿真通道上走完自检和老化。</summary>
public sealed class GroupRunnerTests
{
    private static readonly GroupRunTiming Quick =
        new(TimeSpan.FromSeconds(0.4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(0.4), TimeSpan.FromSeconds(1.5));

    [Fact]
    public async Task FullRun_UsesRecipeVoltage_PowersOffBetweenSteps_AndPasses()
    {
        using var spec = new OfflineControlProject(power: false);
        var plan = new ControlPlanner(spec.Project).Resolve(spec.Group);
        await using var runtime = Simulation.Start(spec.Channels);
        await using var runner = new GroupRunner(runtime);
        Assert.Null(runner.Find(spec.Group));
        Assert.Throws<InvalidOperationException>(() => runner.Stop(spec.Group));

        runner.Initialize(plan);
        await Reach(runner, spec.Group, GroupRunState.WaitingSelfTest);
        runner.StartSelfTest(plan, Plan(spec, RunRecipes.Create([(2.5, 380, 420)], volts: 400)));
        Assert.Throws<InvalidOperationException>(() => runner.Initialize(plan));
        Assert.Throws<InvalidOperationException>(() => runner.Remove(spec.Group));
        await Reach(runner, spec.Group, GroupRunState.WaitingAging);
        await Until(() => spec.Channels[..3].All(id => runtime.GetPhase(id) == ChannelPhase.Idle));

        runner.StartAging(spec.Group, FailDebouncePolicy.Default);
        await Until(() => spec.Channels[..3].All(id => runtime.GetPhase(id) == ChannelPhase.Running));
        await Reach(runner, spec.Group, GroupRunState.Completed);
        Assert.All(spec.Layers[..3], id => Assert.Equal(RunProductState.Pass, runner.Find(spec.Group)!.StateOf(id)));
        await Until(() => spec.Channels[..3].All(id => runtime.GetPhase(id) == ChannelPhase.Idle));
        Assert.All(spec.Channels[3..], id => Assert.Null(runtime[id].Target));

        runner.Remove(spec.Group);
        Assert.Null(runner.Find(spec.Group));
    }

    [Fact]
    public async Task RejectedSetpoint_IsAFault_AndPowersOff()
    {
        using var spec = new OfflineControlProject(power: false);
        var plan = new ControlPlanner(spec.Project).Resolve(spec.Group);
        await using var runtime = Simulation.Start(spec.Channels);
        await using var runner = new GroupRunner(runtime);
        runner.Initialize(plan);
        await Reach(runner, spec.Group, GroupRunState.WaitingSelfTest);

        runner.StartSelfTest(plan, Plan(spec, RunRecipes.Create([(5, null, null)], volts: 5000)));
        await Until(() => runner.Find(spec.Group)!.Message is not null);
        Assert.Equal(GroupRunState.WaitingSelfTest, runner.Find(spec.Group)!.State);
        Assert.Contains("拒绝执行", runner.Find(spec.Group)!.Message);
        await Until(() => spec.Channels[..3].All(id => runtime.GetPhase(id) == ChannelPhase.Idle));
    }

    [Fact]
    public async Task ParentAndChildGroups_CannotRunTheSameChannelsTogether_AndConflictBlocks()
    {
        using var spec = new OfflineControlProject(power: false);
        var editor = new TopologyEditor(spec.Project);
        var parent = editor.CreateGroup(NodeGroupKind.Control, "上级");
        editor.MoveGroup(NodeGroupKind.Control, spec.Group, parent.Id);
        editor.Save();
        var planner = new ControlPlanner(spec.Project);
        var (child, whole) = (planner.Resolve(spec.Group), planner.Resolve(parent.Id));
        await using var runtime = Simulation.Start(spec.Channels);
        await using var runner = new GroupRunner(runtime);
        runner.Initialize(child);
        runner.Initialize(whole);
        await Reach(runner, spec.Group, GroupRunState.WaitingSelfTest);
        await Reach(runner, parent.Id, GroupRunState.WaitingSelfTest);

        var run = Plan(spec, RunRecipes.Create());
        runner.StartSelfTest(child, run);
        Assert.Contains("相同的通道", Assert.Throws<InvalidOperationException>(() => runner.StartSelfTest(whole, run)).Message);
        runner.Stop(spec.Group);
        runner.StartSelfTest(whole, run);

        editor = new TopologyEditor(spec.Project);
        editor.AddPoint(spec.Switch(100).Bind(new(PointOwnerKind.Physical, spec.Cabinet), PointRole.TestPower));
        editor.Save();
        var blocked = new ControlPlanner(spec.Project).Resolve(spec.Group);
        runner.Stop(parent.Id);
        Assert.Contains("共用电源", Assert.Throws<InvalidOperationException>(() => runner.StartSelfTest(blocked, run)).Message);
    }

    [Theory]
    [InlineData("CC", 5, 24, 5)]
    [InlineData("CV", 20, 20, 2)]
    [InlineData("CP", 48, 24, 2)]
    [InlineData("CR", 12, 24, 2)]
    public void Setpoints_FollowRecipe_ForSupplyAndLoad(string mode, double value, double volts, double amps)
    {
        using var spec = new OfflineControlProject(power: false);
        var load = new Dictionary<string, StepParamValue>
        {
            [StepParameters.LoadModeKey] = StepParamValue.FromText(mode), [StepParameters.LoadValueKey] = StepParamValue.FromNumber(value)
        };
        var pack = Plan(spec, RunRecipes.Create([(5, null, null)], volts: 24, load)).Stages[0].Pack;

        Assert.Equal(24, Assert.Single(Simulation.SetpointsOf(pack, ChannelFunction.DcSupply)).Value);
        var target = Simulation.SetpointsOf(pack, ChannelFunction.Load);
        Assert.Equal((volts, amps), (target[Quantity.Voltage], target[Quantity.Current]));
    }

    private static GroupRunPlan Plan(OfflineControlProject spec, (Kernel.Recipes.BurnInRecipe Recipe, TestFlow Flow) source) =>
        GroupRunPlan.Create(source.Recipe, source.Flow, [.. spec.Layers[..3].Select((id, index) =>
            new RunProduct(id, $"层{index + 1}", [$"SN-{index}"], [new(spec.Channels[index], ChannelFunction.DcSupply)]))], [], Quick);

    private static Task Reach(GroupRunner runner, Guid groupId, GroupRunState state) => Until(() => runner.Find(groupId)?.State == state);

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
}
