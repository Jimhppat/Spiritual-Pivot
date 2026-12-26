using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>配方多阶段参数包时序时间轴投影、轨道摘要与溢出保护测试。</summary>
public sealed class RecipeTimelineTests
{
    [Fact]
    public void MultiStageSchedule_ProjectsIntervalsRailSummaries_AndReusesPacks()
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

        // 时序1：参数1 10m + 时序2：参数2 20m + 时序3：参数1 15m = 45m（2700s）
        RecipeStage[] stages =
        [
            new(pack1.Id, StepParamValue.FromNumber(10), "min"),
            new(pack2.Id, StepParamValue.FromNumber(20), "min"),
            new(pack1.Id, StepParamValue.FromNumber(15), "min")
        ];

        var timeline = RecipeTimeline.Build(flow, [pack1, pack2], stages);
        Assert.Equal((2700d, false, 0, true), (timeline.TotalDurationSeconds, timeline.IsOverflow, timeline.InvalidStageCount, timeline.HasContent));
        Assert.Equal(["power", "load"], timeline.Rails.Select(r => r.FunctionCode));
        Assert.Equal(
            [(1, "参数1", 0d, 600d, true), (2, "参数2", 600d, 1800d, true), (3, "参数1", 1800d, 2700d, true)],
            timeline.Stages.Select(s => (s.Index, s.PackName, s.StartSeconds, s.EndSeconds, s.IsValid)));

        Assert.Equal("12 V · 5 A", timeline.Stages[0].RailSummaries["power"]);
        Assert.Equal("恒流 2 A", timeline.Stages[0].RailSummaries["load"]);
        Assert.Equal("24 V · 8 A", timeline.Stages[1].RailSummaries["power"]);
        Assert.Equal("恒功率 60 W", timeline.Stages[1].RailSummaries["load"]);
        Assert.Equal("12 V · 5 A", timeline.Stages[2].RailSummaries["power"]);

        // 传入独立 StepTimings 时，额外汇报单次流程步骤延时且不影响阶段总时长。
        PlanStep waitStep = new("wait");
        var timedFlow = new TestFlow(Guid.CreateVersion7(), "含延时流程", new StepPlan([pOn, waitStep, new PlanStep("power", true)]));
        var timings = new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
        {
            [waitStep.StepId] = new Dictionary<string, StepParamValue> { ["duration"] = StepParamValue.FromNumber(45), ["unit"] = StepParamValue.FromText("s") }
        };
        var withTimings = RecipeTimeline.Build(timedFlow, [pack1], stages[..1], timings);
        Assert.Equal((600d, 45d, false), (withTimings.TotalDurationSeconds, withTimings.FlowStepDurationSeconds, withTimings.IsFlowStepOverflow));
    }

    [Fact]
    public void EmptyInvalidAndOverflowStages_DegradeGracefullyWithoutNaN()
    {
        var empty = RecipeTimeline.Build(null, [], []);
        Assert.Equal((0d, false, 0, false), (empty.TotalDurationSeconds, empty.IsOverflow, empty.InvalidStageCount, empty.HasContent));

        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1");
        var partial = RecipeTimeline.Build(null, [pack], [
            new(Guid.Empty, StepParamValue.FromNumber(10), "min"),
            new(pack.Id, StepParamValue.InvalidNumber("bad"), "min"),
            new(pack.Id, StepParamValue.FromNumber(30), "s")
        ]);
        Assert.Equal((630d, false, 2), (partial.TotalDurationSeconds, partial.IsOverflow, partial.InvalidStageCount));
        Assert.Equal([false, false, true], partial.Stages.Select(s => s.IsValid));
        Assert.All(partial.Stages, s => Assert.True(double.IsFinite(s.StartSeconds) && double.IsFinite(s.EndSeconds)));

        var overflow = RecipeTimeline.Build(null, [pack], [
            new(pack.Id, StepParamValue.FromNumber(double.MaxValue / 10), "s"),
            new(pack.Id, StepParamValue.FromNumber(double.MaxValue), "s")
        ]);
        Assert.True(overflow.IsOverflow);
        Assert.Equal(0d, overflow.TotalDurationSeconds);
        Assert.All(overflow.Stages, s => Assert.True(double.IsFinite(s.StartSeconds) && double.IsFinite(s.EndSeconds)));
    }
}
