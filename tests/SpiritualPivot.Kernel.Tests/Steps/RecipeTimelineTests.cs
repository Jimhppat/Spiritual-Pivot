using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>配方串行时序组、单段重复、嵌套循环、组总时长与外部总时长回绕截断测试。</summary>
public sealed class RecipeTimelineTests
{
    [Fact]
    public void MultiStageSchedule_ProjectsIntervalsRailSummaries_AndFlowOwnedDelay()
    {
        PlanStep pOn = new("power"), lOn = new("load");
        var flow = new TestFlow(Guid.CreateVersion7(), "标准流程", new StepPlan([
            pOn, lOn, new PlanStep("load", true), new PlanStep("power", true)
        ]));
        var pack1 = new RecipeParameterPack(Guid.CreateVersion7(), "参数1", new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
        {
            [pOn.StepId] = new Dictionary<string, StepParamValue> { ["voltage"] = StepParamValue.FromNumber(12), ["currentLimit"] = StepParamValue.FromNumber(5) },
            [lOn.StepId] = new Dictionary<string, StepParamValue> { ["mode"] = StepParamValue.FromText("CC"), ["value"] = StepParamValue.FromNumber(2) }
        });
        var pack2 = new RecipeParameterPack(Guid.CreateVersion7(), "参数2", new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
        {
            [pOn.StepId] = new Dictionary<string, StepParamValue> { ["voltage"] = StepParamValue.FromNumber(24), ["currentLimit"] = StepParamValue.FromNumber(8) },
            [lOn.StepId] = new Dictionary<string, StepParamValue> { ["mode"] = StepParamValue.FromText("CP"), ["value"] = StepParamValue.FromNumber(60) }
        });

        var g1 = Group("时序组 1",
            new RecipeStage(pack1.Id, StepParamValue.FromNumber(10), "min"),
            new RecipeStage(pack2.Id, StepParamValue.FromNumber(20), "min"),
            new RecipeStage(pack1.Id, StepParamValue.FromNumber(15), "min"));

        var timeline = RecipeTimeline.Build(flow, [pack1, pack2], [g1]);
        Assert.Equal((2700d, 2700d, false, 0, true), (
            timeline.TotalDurationSeconds, timeline.CycleDurationSeconds,
            timeline.IsOverflow, timeline.InvalidStageCount, timeline.HasContent));
        Assert.Equal(["power", "load"], timeline.Rails.Select(r => r.FunctionCode));
        var groupBar = Assert.Single(timeline.Groups);
        Assert.Equal((1, "时序组 1", 0d, 2700d, false), (groupBar.Index, groupBar.GroupName, groupBar.StartSeconds, groupBar.EndSeconds, groupBar.IsClipped));
        Assert.Equal(
            [(1, 1, "参数1", 0d, 600d, true), (1, 2, "参数2", 600d, 1800d, true), (1, 3, "参数1", 1800d, 2700d, true)],
            timeline.Stages.Select(s => (s.GroupIndex, s.Index, s.PackName, s.StartSeconds, s.EndSeconds, s.IsValid)));

        Assert.Equal("12 V · 5 A", timeline.Stages[0].RailSummaries["power"]);
        Assert.Equal("恒流 2 A", timeline.Stages[0].RailSummaries["load"]);
        Assert.Equal("24 V · 8 A", timeline.Stages[1].RailSummaries["power"]);
        Assert.Equal("恒功率 60 W", timeline.Stages[1].RailSummaries["load"]);

        // 流程固定延时由 TestFlow 的 wait 步骤直接计算（支持毫秒精度），不混入阶段时长。
        var waitStep = new PlanStep("wait", delay: new(StepParamValue.FromNumber(500), "ms"));
        var timedFlow = new TestFlow(Guid.CreateVersion7(), "含延时流程", new StepPlan([pOn, waitStep, new PlanStep("power", true)]));
        var withFlowDelay = RecipeTimeline.Build(timedFlow, [pack1], [Group("组1", new RecipeStage(pack1.Id, StepParamValue.FromNumber(10), "min"))]);
        Assert.Equal((600d, 0.5d, false), (withFlowDelay.TotalDurationSeconds, withFlowDelay.FlowStepDurationSeconds, withFlowDelay.IsFlowStepOverflow));
        Assert.Equal(["power"], withFlowDelay.Rails.Select(r => r.FunctionCode));

        // 流程包含多种 PLC 接触器时自动按类型生成独立轨道且无空摘要。
        var plcFlow = new TestFlow(Guid.CreateVersion7(), "含PLC流程", new StepPlan([
            new PlanStep("plc"), new PlanStep("plc", false, contactor: "load_output"),
            pOn, new PlanStep("power", true),
            new PlanStep("plc", true, contactor: "load_output"), new PlanStep("plc", true)
        ]));
        var withPlc = RecipeTimeline.Build(plcFlow, [pack1], [Group("组1", new RecipeStage(pack1.Id, StepParamValue.FromNumber(10), "min"))]);
        Assert.Equal(
            [("power", "电源"), ("plc:main_power", "PLC·主电源接触器"), ("plc:load_output", "PLC·负载输出接触器")],
            withPlc.Rails.Select(r => (r.FunctionCode, r.Category)));
        Assert.False(withPlc.Stages[0].RailSummaries.ContainsKey("plc:main_power"));
        Assert.False(withPlc.Stages[0].RailSummaries.ContainsKey("plc:load_output"));
    }

    [Fact]
    public void SequentialGroups_EnforceBarrier_PerGroupWrap_AndOuterRecipeWrapWithClipping()
    {
        var p1 = new RecipeParameterPack(Guid.CreateVersion7(), "低压");
        var p2 = new RecipeParameterPack(Guid.CreateVersion7(), "高压");

        // 组1（重复2次 × 10m = 20m）必须全部执行完，组2（15m，开启组总时长 40m -> 回绕 15+15+10 截断）才开始。
        var g1 = new RecipeScheduleGroup(Guid.CreateVersion7(), "预热组",
            [new RecipeStage(p1.Id, StepParamValue.FromNumber(10), "min", RepeatCount: 2)]);
        var g2 = new RecipeScheduleGroup(Guid.CreateVersion7(), "高压老化组",
            [new RecipeStage(p2.Id, StepParamValue.FromNumber(15), "min")],
            TotalDuration: new(StepParamValue.FromNumber(40), "min"));

        var seq = RecipeTimeline.Build(null, [p1, p2], [g1, g2]);
        Assert.Equal((3600d, 3600d, false), (seq.CycleDurationSeconds, seq.TotalDurationSeconds, seq.IsTruncated));
        Assert.Equal(
            [(1, "预热组", 0d, 1200d, false), (2, "高压老化组", 1200d, 3600d, false)],
            seq.Groups.Select(g => (g.Index, g.GroupName, g.StartSeconds, g.EndSeconds, g.IsClipped)));
        Assert.Equal(
            [(1, 0d, 600d, false), (1, 600d, 1200d, false), (2, 1200d, 2100d, false), (2, 2100d, 3000d, false), (2, 3000d, 3600d, true)],
            seq.Stages.Select(s => (s.GroupIndex, s.StartSeconds, s.EndSeconds, s.IsClipped)));

        // 外层配方总时长 90m（单大轮 = 60m -> 跑完组1+组2后回卷到组1 20m + 组2 10m，同时截断组2与末尾阶段）。
        var outerWrap = RecipeTimeline.Build(null, [p1, p2], [g1, g2], totalDuration: new(StepParamValue.FromNumber(90), "min"));
        Assert.Equal((3600d, 5400d, 5400d, false), (
            outerWrap.CycleDurationSeconds, outerWrap.TargetDurationSeconds, outerWrap.TotalDurationSeconds, outerWrap.IsTruncated));
        Assert.Equal(
            [(1, 0d, 1200d, false), (2, 1200d, 3600d, false), (1, 3600d, 4800d, false), (2, 4800d, 5400d, true)],
            outerWrap.Groups.Select(g => (g.Index, g.StartSeconds, g.EndSeconds, g.IsClipped)));
        Assert.Equal((4800d, 5400d, true), (outerWrap.Stages[^1].StartSeconds, outerWrap.Stages[^1].EndSeconds, outerWrap.Stages[^1].IsClipped));
    }

    [Fact]
    public void SingleStageRepeat_NestedLoops_AndExternalTotalDurationWrapAround_WorkAccurately()
    {
        var p1 = new RecipeParameterPack(Guid.CreateVersion7(), "参数1");
        var p2 = new RecipeParameterPack(Guid.CreateVersion7(), "参数2");

        var repeated = RecipeTimeline.Build(null, [p1, p2], [Group("组1",
            new RecipeStage(p1.Id, StepParamValue.FromNumber(10), "min", RepeatCount: 5),
            new RecipeStage(p2.Id, StepParamValue.FromNumber(20), "min"))]);
        Assert.Equal((4200d, 4200d, 6), (repeated.TotalDurationSeconds, repeated.ExpandedDurationSeconds, repeated.Stages.Count));
        Assert.Equal([1, 1, 1, 1, 1, 2], repeated.Stages.Select(s => s.Index));

        var loopTimeline = RecipeTimeline.Build(null, [p1, p2], [Group("组1",
            new RecipeStageLoop(2, [
                new RecipeStage(p1.Id, StepParamValue.FromNumber(10), "min"),
                new RecipeStage(p2.Id, StepParamValue.FromNumber(20), "min")
            ]))]);
        Assert.Equal((3600d, 4), (loopTimeline.TotalDurationSeconds, loopTimeline.Stages.Count));

        var cycleGroup = Group("组1",
            new RecipeStage(p1.Id, StepParamValue.FromNumber(10), "min"),
            new RecipeStage(p2.Id, StepParamValue.FromNumber(20), "min"));
        var wrap = RecipeTimeline.Build(null, [p1, p2], [cycleGroup], totalDuration: new(StepParamValue.FromNumber(75), "min"));
        Assert.Equal([600d, 1200d, 600d, 1200d, 600d, 300d], wrap.Stages.Select(s => s.DurationSeconds));
        Assert.Equal([false, false, false, false, false, true], wrap.Stages.Select(s => s.IsClipped));

        var exact = RecipeTimeline.Build(null, [p1, p2], [cycleGroup], totalDuration: new(StepParamValue.FromNumber(60), "min"));
        Assert.Equal(4, exact.Stages.Count);
        Assert.All(exact.Stages, s => Assert.False(s.IsClipped));

        var earlyClip = RecipeTimeline.Build(null, [p1, p2], [cycleGroup], totalDuration: new(StepParamValue.FromNumber(5), "min"));
        var only = Assert.Single(earlyClip.Stages);
        Assert.Equal((0d, 300d, true), (only.StartSeconds, only.EndSeconds, only.IsClipped));

        var capped = RecipeTimeline.Build(null, [p1, p2], [cycleGroup],
            totalDuration: new(StepParamValue.FromNumber(1000), "h"), maxExpandedSegments: 20);
        Assert.True(capped.IsTruncated);
        Assert.Equal(3_600_000d, capped.TotalDurationSeconds);
        Assert.Equal(20, capped.Stages.Count);
    }

    [Fact]
    public void EmptyInvalidZeroCycleAndOverflowGroups_DegradeGracefullyWithoutHangOrNaN()
    {
        var empty = RecipeTimeline.Build(null, [], []);
        Assert.Equal((0d, false, 0, false), (empty.TotalDurationSeconds, empty.IsOverflow, empty.InvalidStageCount, empty.HasContent));

        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1");
        // 零时长周期配合组/外层总时长时不得死循环。
        var zeroGroup = new RecipeScheduleGroup(Guid.CreateVersion7(), "零组",
            [new RecipeStage(pack.Id, StepParamValue.InvalidNumber("bad"), "min")],
            TotalDuration: new(StepParamValue.FromNumber(10), "min"));
        var zeroCycleWithTarget = RecipeTimeline.Build(null, [pack], [zeroGroup],
            totalDuration: new(StepParamValue.FromNumber(30), "min"));
        Assert.Equal((0d, 1800d), (zeroCycleWithTarget.CycleDurationSeconds, zeroCycleWithTarget.TotalDurationSeconds));
        Assert.True(zeroCycleWithTarget.Stages.Count > 0);

        var partial = RecipeTimeline.Build(null, [pack], [Group("组1",
            new RecipeStage(Guid.Empty, StepParamValue.FromNumber(10), "min"),
            new RecipeStage(pack.Id, StepParamValue.InvalidNumber("bad"), "min"),
            new RecipeStage(pack.Id, StepParamValue.FromNumber(30), "s"))]);
        Assert.Equal((630d, false, 2), (partial.TotalDurationSeconds, partial.IsOverflow, partial.InvalidStageCount));
        Assert.Equal([false, false, true], partial.Stages.Select(s => s.IsValid));
        Assert.All(partial.Stages, s => Assert.True(double.IsFinite(s.StartSeconds) && double.IsFinite(s.EndSeconds)));

        var overflow = RecipeTimeline.Build(null, [pack], [Group("组1",
            new RecipeStage(pack.Id, StepParamValue.FromNumber(double.MaxValue / 10), "s"),
            new RecipeStage(pack.Id, StepParamValue.FromNumber(double.MaxValue), "s"))]);
        Assert.True(overflow.IsOverflow);
        Assert.Equal(0d, overflow.TotalDurationSeconds);
        Assert.All(overflow.Stages, s => Assert.True(double.IsFinite(s.StartSeconds) && double.IsFinite(s.EndSeconds)));
    }

    [Fact]
    public void ExtremeGroupTargetsZeroProgressAndOuterCapWithOverflow_DegradeSafely()
    {
        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1");

        // 两个 1e308 秒目标组串联导致 groupStart + gt 溢出时不得抛出异常或死循环。
        var hugeA = new RecipeScheduleGroup(Guid.CreateVersion7(), "超大A",
            [new RecipeStage(pack.Id, StepParamValue.FromNumber(1e308), "s")],
            TotalDuration: new(StepParamValue.FromNumber(1e308), "s"));
        var hugeB = new RecipeScheduleGroup(Guid.CreateVersion7(), "超大B",
            [new RecipeStage(pack.Id, StepParamValue.FromNumber(1e308), "s")],
            TotalDuration: new(StepParamValue.FromNumber(1e308), "s"));
        var huge = RecipeTimeline.Build(null, [pack], [hugeA, hugeB]);
        Assert.True(huge.IsTruncated);
        Assert.All(huge.Stages, s => Assert.True(double.IsFinite(s.StartSeconds) && double.IsFinite(s.EndSeconds)));

        // 极小步长 1e-13s 在组内回绕无进展时应置位 IsTruncated 并退出。
        var tinyGroup = new RecipeScheduleGroup(Guid.CreateVersion7(), "微步",
            [new RecipeStage(pack.Id, StepParamValue.FromNumber(1e-13), "s")],
            TotalDuration: new(StepParamValue.FromNumber(10), "s"));
        var tiny = RecipeTimeline.Build(null, [pack], [tinyGroup]);
        Assert.True(tiny.IsTruncated);

        // 后续组溢出导致 recipeCycle 溢出时，外层 totalDuration 仍应截断展开上限。
        var normalGroup = Group("正常组", new RecipeStage(pack.Id, StepParamValue.FromNumber(6), "s"));
        var overflowGroup = Group("溢出组",
            new RecipeStage(pack.Id, StepParamValue.FromNumber(double.MaxValue / 2), "s"),
            new RecipeStage(pack.Id, StepParamValue.FromNumber(double.MaxValue / 2), "s"),
            new RecipeStage(pack.Id, StepParamValue.FromNumber(double.MaxValue / 2), "s"));
        var capped = RecipeTimeline.Build(null, [pack], [normalGroup, overflowGroup],
            totalDuration: new(StepParamValue.FromNumber(10), "s"));
        Assert.True(capped.ExpandedDurationSeconds <= 10d + 1e-6);
        Assert.All(capped.Stages, s => Assert.True(s.EndSeconds <= 10d + 1e-6));
    }

    [Fact]
    public void ExactBoundaryOuterCapClipping_AndEmptyGroupTargetDuration_AreAccurate()
    {
        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1");

        // 组内 [10s, 10s, 10s] 在外层 20s 截断时恰好落于边界，组仍应标记 IsClipped = true。
        var threeStages = Group("三段组",
            new RecipeStage(pack.Id, StepParamValue.FromNumber(10), "s"),
            new RecipeStage(pack.Id, StepParamValue.FromNumber(10), "s"),
            new RecipeStage(pack.Id, StepParamValue.FromNumber(10), "s"));
        var boundaryClip = RecipeTimeline.Build(null, [pack], [threeStages],
            totalDuration: new(StepParamValue.FromNumber(20), "s"));
        Assert.True(Assert.Single(boundaryClip.Groups).IsClipped);
        Assert.Equal(2, boundaryClip.Stages.Count);

        // 空组带 TotalDuration = 10s + [5s] 组，总时长与展开时长均为 5s 且未截断。
        var emptyTargeted = new RecipeScheduleGroup(Guid.CreateVersion7(), "空组", [],
            TotalDuration: new(StepParamValue.FromNumber(10), "s"));
        var validGroup = Group("有效组", new RecipeStage(pack.Id, StepParamValue.FromNumber(5), "s"));
        var combined = RecipeTimeline.Build(null, [pack], [emptyTargeted, validGroup]);
        Assert.Equal((5d, 5d, false), (combined.TotalDurationSeconds, combined.ExpandedDurationSeconds, combined.IsTruncated));
    }

    private static RecipeScheduleGroup Group(string name, params RecipeScheduleItem[] items) =>
        new(Guid.CreateVersion7(), name, items);
}
