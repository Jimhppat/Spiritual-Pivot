using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Kernel.Topology;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>控制组绑定测试配方与按组解析 PLC 接触器的单元测试。</summary>
public sealed class GroupRecipePlanTests
{
    private const NodeGroupKind Control = NodeGroupKind.Control;

    [Fact]
    public void SamePlcRecipe_ResolvesExclusiveContactorsPerControlGroup()
    {
        using var spec = new OfflineControlProject();
        var editor = new TopologyEditor(spec.Project);
        var groupB = editor.CreateGroup(Control, "B");
        editor.AddToGroup(Control, groupB.Id, spec.Layers[3..]);
        editor.AddPoint(new PlcPoint(spec.Plc, "VW", 400, "A反馈", PointType.Int16, false, "",
            Presets: "OFF:0=关;ON:1=开", Step: 2).Bind(new(PointOwnerKind.Physical, spec.Layers[0]), PointRole.RunFeedback));
        editor.AddPoint(spec.Switch(200).Bind(new(PointOwnerKind.Control, groupB.Id), PointRole.GroupRun));
        editor.AddPoint(new PlcPoint(spec.Plc, "VW", 402, "B反馈", PointType.Int16, false, "",
            Presets: "OFF:0=关;ON:1=开", Step: 2).Bind(new(PointOwnerKind.Control, groupB.Id), PointRole.RunFeedback));
        editor.Save();

        var (flow, recipe) = CreateValidPair(includePlc: true, includePower: true, includeLoad: false);
        var planner = new ControlPlanner(spec.Project);
        var planA = GroupRecipePlanner.Resolve(planner.Resolve(spec.Group), recipe, flow, spec.Project.GetChannels());
        var planB = GroupRecipePlanner.Resolve(planner.Resolve(groupB.Id), recipe, flow, spec.Project.GetChannels());

        Assert.True(planA.IsReady);
        Assert.True(planA.UsesPlc);
        Assert.Equal(["VW102", "VW104", "VW106"], planA.PlcContactors.Select(c => c.Point.Address));
        Assert.Equal((7, 2, "VW400"), (planA.PlcContactors[0].Start.Value, planA.PlcContactors[0].Stop.Value, planA.PlcContactors[0].Feedback?.Address));

        Assert.True(planB.IsReady);
        Assert.True(planB.UsesPlc);
        var cmdB = Assert.Single(planB.PlcContactors);
        Assert.Equal(("VW200", 7, 2, "VW402"), (cmdB.Point.Address, cmdB.Start.Value, cmdB.Stop.Value, cmdB.Feedback?.Address));
    }

    [Fact]
    public void PlcRecipe_OnGroupWithoutContactors_BlocksWithClearReason()
    {
        using var spec = new OfflineControlProject(power: false);
        var (flow, recipe) = CreateValidPair(includePlc: true, includePower: true, includeLoad: false);

        var resolved = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), recipe, flow);
        Assert.False(resolved.IsReady);
        Assert.True(resolved.UsesPlc);
        Assert.Empty(resolved.PlcContactors);
        Assert.Contains("接触器", resolved.BlockingReason);
        Assert.Contains("点位表", resolved.BlockingReason);
    }

    [Fact]
    public void SharedCircuitConflict_BlocksRecipePlan_AndEmitsZeroContactors()
    {
        using var spec = new OfflineControlProject(power: false);
        var editor = new TopologyEditor(spec.Project);
        editor.AddPoint(spec.Switch(100).Bind(new(PointOwnerKind.Physical, spec.Cabinet), PointRole.TestPower));
        editor.Save();

        var (flow, recipe) = CreateValidPair(includePlc: true, includePower: true, includeLoad: false);
        var resolved = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), recipe, flow);
        Assert.False(resolved.IsReady);
        Assert.Empty(resolved.PlcContactors);
        Assert.Contains(resolved.Issues, issue => issue.Contains("共用电源"));
    }

    [Fact]
    public void NonPlcRecipe_OnGroupWithoutContactors_IsReadyWithEmptyContactors()
    {
        using var spec = new OfflineControlProject(power: false);
        var (flow, recipe) = CreateValidPair(includePlc: false, includePower: true, includeLoad: true);

        var resolved = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), recipe, flow);
        Assert.True(resolved.IsReady);
        Assert.False(resolved.UsesPlc);
        Assert.True(resolved.UsesPower);
        Assert.True(resolved.UsesLoad);
        Assert.Empty(resolved.PlcContactors);
        Assert.Null(resolved.BlockingReason);
    }

    [Fact]
    public void InvalidOrMissingFlowRecipeOrChannels_BlocksReadiness()
    {
        using var spec = new OfflineControlProject();
        var controlPlan = new ControlPlanner(spec.Project).Resolve(spec.Group);
        var (flow, validRecipe) = CreateValidPair(includePlc: true, includePower: true, includeLoad: false);

        // 未绑定流程、流程缺失、标识不匹配均阻断就绪。
        Assert.Contains("未绑定", GroupRecipePlanner.Resolve(controlPlan, new BurnInRecipe("未绑", "P"), null).BlockingReason);
        Assert.Contains("缺失", GroupRecipePlanner.Resolve(controlPlan, validRecipe, null).BlockingReason);
        var otherFlow = new TestFlow(Guid.CreateVersion7(), "其他流程", flow.Plan);
        Assert.Contains("不一致", GroupRecipePlanner.Resolve(controlPlan, validRecipe, otherFlow).BlockingReason);

        // 空流程与未闭合步骤均阻断。
        var emptyFlow = new TestFlow(flow.Id, "空流程", new StepPlan([]));
        Assert.False(GroupRecipePlanner.Resolve(controlPlan, validRecipe, emptyFlow).IsReady);
        var unclosed = new TestFlow(flow.Id, "未闭合", new StepPlan([new PlanStep(FlowFunctions.Plc.Code, false)]));
        Assert.Contains("测试流程", GroupRecipePlanner.Resolve(controlPlan, validRecipe, unclosed).BlockingReason);

        // 配方参数错误（非法电压 0）阻断。
        var powerStep = flow.Plan.ParameterSteps().First();
        var badPack = new RecipeParameterPack(Guid.CreateVersion7(), "错包",
            new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
            {
                [powerStep.StepId] = new Dictionary<string, StepParamValue> { [StepParameters.VoltageKey] = StepParamValue.FromNumber(0) }
            });
        var badRecipe = validRecipe with
        {
            ParameterPacks = [badPack],
            ScheduleGroups = [new(Guid.CreateVersion7(), "组1", [new RecipeStage(badPack.Id, StepParamValue.FromNumber(5), "min")])]
        };
        Assert.Contains("测试配方", GroupRecipePlanner.Resolve(controlPlan, badRecipe, flow).BlockingReason);

        // 零通道控制组绑定含电源步骤的配方时阻断。
        var editor = new TopologyEditor(spec.Project);
        foreach (var ch in spec.Project.GetChannels()) editor.DeleteChannel(ch.NodeId, ch.Id);
        editor.Save();
        var noChannelPlan = new ControlPlanner(spec.Project).Resolve(spec.Group);
        Assert.Contains("逻辑通道", GroupRecipePlanner.Resolve(noChannelPlan, validRecipe, flow).BlockingReason);
    }

    [Fact]
    public void MultiStageRecipe_PropagatesTotalDurationAndChannelCounts()
    {
        using var spec = new OfflineControlProject();
        var editor = new TopologyEditor(spec.Project);
        var existing = spec.Project.GetChannels();
        editor.SetChannelFunctions(new Dictionary<Guid, ChannelFunction>
        {
            [existing[0].Id] = ChannelFunction.DcSupply,
            [existing[1].Id] = ChannelFunction.DcSupply,
            [existing[2].Id] = ChannelFunction.Load
        }, _ => TestDevices.Easy302);
        editor.Save();

        var (flow, baseRecipe) = CreateValidPair(includePlc: true, includePower: true, includeLoad: true);
        var pack = baseRecipe.ParameterPacks[0];
        var multiStage = baseRecipe with
        {
            ScheduleGroups =
            [
                new(Guid.CreateVersion7(), "组1",
                [
                    new RecipeStage(pack.Id, StepParamValue.FromNumber(10), "min"),
                    new RecipeStage(pack.Id, StepParamValue.FromNumber(20), "min")
                ])
            ]
        };

        var resolved = GroupRecipePlanner.Resolve(
            new ControlPlanner(spec.Project).Resolve(spec.Group), multiStage, flow, spec.Project.GetChannels());
        Assert.True(resolved.IsReady);
        Assert.Equal((1800d, false, 2, 1),
            (resolved.TotalDurationSeconds, resolved.IsDurationOverflow, resolved.PowerChannelCount, resolved.LoadChannelCount));
    }

    [Fact]
    public void TypedContactorRecipe_RequiresUsedTypesOnly_IgnoresUnused_AndPinpointsMissingOrConflictingType()
    {
        using var spec = new OfflineControlProject();
        var editor = new TopologyEditor(spec.Project);
        var groupOwner = new PointOwner(PointOwnerKind.Control, spec.Group);
        // 绑定负载输出接触器与未使用的辅助接触器。
        editor.AddPoint(spec.Switch(200).Bind(groupOwner, PointRole.LoadOutputContactor));
        editor.AddPoint(spec.Switch(210).Bind(groupOwner, PointRole.AuxiliaryContactor));
        editor.Save();

        var dualFlow = new TestFlow(Guid.CreateVersion7(), "双接触器流程", new StepPlan([
            new PlanStep("plc", false, contactor: "main_power"),
            new PlanStep("plc", false, contactor: "load_output"),
            new PlanStep("power", false),
            new PlanStep("hold", false),
            new PlanStep("power", true),
            new PlanStep("plc", true, contactor: "load_output"),
            new PlanStep("plc", true, contactor: "main_power")
        ]));
        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1");
        var dualRecipe = new BurnInRecipe("双接触器配方", "SP-02")
        {
            FlowId = dualFlow.Id,
            ParameterPacks = [pack],
            ScheduleGroups = [new(Guid.CreateVersion7(), "组1", [new RecipeStage(pack.Id, StepParamValue.FromNumber(10), "min")])]
        };

        var ready = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), dualRecipe, dualFlow);
        Assert.True(ready.IsReady);
        Assert.Equal(["main_power", "load_output"], ready.ContactorBindings.Select(b => b.ContactorCode));
        Assert.Equal(["VW102", "VW104", "VW106"], ready.ContactorBindings[0].Commands.Select(c => c.Point.Address));
        Assert.Equal(["VW200"], ready.ContactorBindings[1].Commands.Select(c => c.Point.Address));
        Assert.DoesNotContain(ready.PlcContactors, c => c.Point.Address == "VW210");

        // 删除负载输出接触器后精准报错提示缺少“负载输出接触器”。
        editor = new TopologyEditor(spec.Project);
        editor.DeletePoints(spec.Plc, [editor.GetPoints(spec.Plc).Single(p => p.Role == PointRole.LoadOutputContactor)]);
        editor.Save();
        var missing = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), dualRecipe, dualFlow);
        Assert.False(missing.IsReady);
        Assert.Contains("负载输出接触器", missing.BlockingReason);

        // 仅在柜体级绑定负载输出接触器（组只占一半）触发共用冲突并清空接触器列表。
        editor = new TopologyEditor(spec.Project);
        editor.AddPoint(spec.Switch(220).Bind(new(PointOwnerKind.Physical, spec.Cabinet), PointRole.LoadOutputContactor));
        editor.Save();
        var conflict = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), dualRecipe, dualFlow);
        Assert.False(conflict.IsReady);
        Assert.Contains("共用负载输出接触器", conflict.BlockingReason);
        Assert.Empty(conflict.ContactorBindings);
        Assert.Empty(conflict.PlcContactors);
    }

    [Fact]
    public void GroupAWithPhysicalTestPower_DoesNotBlockGroupB_NonPlcOrLoadOutputOnly_AndMainPowerReportsMissing()
    {
        using var spec = new OfflineControlProject(power: false);
        var editor = new TopologyEditor(spec.Project);
        for (var i = 0; i < 3; i++)
            editor.AddPoint(spec.Switch(102 + i * 2).Bind(new(PointOwnerKind.Physical, spec.Layers[i]), PointRole.TestPower));
        var groupB = editor.CreateGroup(Control, "B");
        editor.AddToGroup(Control, groupB.Id, spec.Layers[3..]);
        editor.AddPoint(spec.Switch(240).Bind(new(PointOwnerKind.Control, groupB.Id), PointRole.LoadOutputContactor));
        editor.Save();

        var controlB = new ControlPlanner(spec.Project).Resolve(groupB.Id);
        var (nonPlcFlow, nonPlcRecipe) = CreateValidPair(includePlc: false, includePower: true, includeLoad: false);
        Assert.True(GroupRecipePlanner.Resolve(controlB, nonPlcRecipe, nonPlcFlow).IsReady);

        var loadOutFlow = new TestFlow(Guid.CreateVersion7(), "负载接触器流程", new StepPlan([
            new PlanStep("plc", false, contactor: "load_output"),
            new PlanStep("hold", false),
            new PlanStep("plc", true, contactor: "load_output")
        ]));
        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1");
        var loadOutRecipe = new BurnInRecipe("仅负载接触器", "SP-B")
        {
            FlowId = loadOutFlow.Id,
            ParameterPacks = [pack],
            ScheduleGroups = [new(Guid.CreateVersion7(), "组1", [new RecipeStage(pack.Id, StepParamValue.FromNumber(5), "min")])]
        };
        var loadOutPlan = GroupRecipePlanner.Resolve(controlB, loadOutRecipe, loadOutFlow);
        Assert.True(loadOutPlan.IsReady);
        Assert.Equal(["VW240"], loadOutPlan.PlcContactors.Select(c => c.Point.Address));

        var (mainFlow, mainRecipe) = CreateValidPair(includePlc: true, includePower: false, includeLoad: false);
        var mainPlan = GroupRecipePlanner.Resolve(controlB, mainRecipe, mainFlow);
        Assert.False(mainPlan.IsReady);
        Assert.Contains("主电源接触器", mainPlan.BlockingReason);
    }

    private static (TestFlow Flow, BurnInRecipe Recipe) CreateValidPair(bool includePlc, bool includePower, bool includeLoad)
    {
        var steps = new List<PlanItem>();
        if (includePlc) steps.Add(new PlanStep(FlowFunctions.Plc.Code, false));
        if (includePower) steps.Add(new PlanStep(FlowFunctions.Power.Code, false));
        if (includeLoad) steps.Add(new PlanStep(FlowFunctions.Load.Code, false));
        steps.Add(new PlanStep(FlowFunctions.Hold.Code, false));
        if (includeLoad) steps.Add(new PlanStep(FlowFunctions.Load.Code, true));
        if (includePower) steps.Add(new PlanStep(FlowFunctions.Power.Code, true));
        if (includePlc) steps.Add(new PlanStep(FlowFunctions.Plc.Code, true));

        var flow = new TestFlow(Guid.CreateVersion7(), "标准测试流程", new StepPlan(steps));
        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1");
        var recipe = new BurnInRecipe("标准老化", "SP-01")
        {
            FlowId = flow.Id,
            ParameterPacks = [pack],
            ScheduleGroups = [new(Guid.CreateVersion7(), "预热组", [new RecipeStage(pack.Id, StepParamValue.FromNumber(10), "min")])]
        };
        return (flow, recipe);
    }
}
