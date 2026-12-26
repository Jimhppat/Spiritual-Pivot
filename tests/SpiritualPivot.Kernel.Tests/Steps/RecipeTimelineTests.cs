using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>配方多阶段参数包时序、单段重复、嵌套循环与外部总时长回绕截断测试。</summary>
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

        RecipeScheduleItem[] stages =
        [
            new RecipeStage(pack1.Id, StepParamValue.FromNumber(10), "min"),
            new RecipeStage(pack2.Id, StepParamValue.FromNumber(20), "min"),
            new RecipeStage(pack1.Id, StepParamValue.FromNumber(15), "min")
        ];

        var timeline = RecipeTimeline.Build(flow, [pack1, pack2], stages);
        Assert.Equal((2700d, 2700d, false, 0, true), (
            timeline.TotalDurationSeconds, timeline.CycleDurationSeconds,
            timeline.IsOverflow, timeline.InvalidStageCount, timeline.HasContent));
        Assert.Equal(["power", "load"], timeline.Rails.Select(r => r.FunctionCode));
        Assert.Equal(
            [(1, "参数1", 0d, 600d, true), (2, "参数2", 600d, 1800d, true), (3, "参数1", 1800d, 2700d, true)],
            timeline.Stages.Select(s => (s.Index, s.PackName, s.StartSeconds, s.EndSeconds, s.IsValid)));

        Assert.Equal("12 V · 5 A", timeline.Stages[0].RailSummaries["power"]);
        Assert.Equal("恒流 2 A", timeline.Stages[0].RailSummaries["load"]);
        Assert.Equal("24 V · 8 A", timeline.Stages[1].RailSummaries["power"]);
        Assert.Equal("恒功率 60 W", timeline.Stages[1].RailSummaries["load"]);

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
    public void SingleStageRepeat_NestedLoops_AndExternalTotalDurationWrapAround_WorkAccurately()
    {
        var p1 = new RecipeParameterPack(Guid.CreateVersion7(), "参数1");
        var p2 = new RecipeParameterPack(Guid.CreateVersion7(), "参数2");

        // 阶段1 重复 5 次（每次 10m = 50m）+ 阶段2 1 次（20m）= 70m（4200s）。
        RecipeScheduleItem[] singleRepeat =
        [
            new RecipeStage(p1.Id, StepParamValue.FromNumber(10), "min", RepeatCount: 5),
            new RecipeStage(p2.Id, StepParamValue.FromNumber(20), "min")
        ];
        var repeated = RecipeTimeline.Build(null, [p1, p2], singleRepeat);
        Assert.Equal((4200d, 4200d, 6), (repeated.TotalDurationSeconds, repeated.ExpandedDurationSeconds, repeated.Stages.Count));
        Assert.Equal([1, 1, 1, 1, 1, 2], repeated.Stages.Select(s => s.Index));

        // 多阶段嵌套循环：(阶段1 10m + 阶段2 20m) × 2 = 60m（3600s）。
        RecipeScheduleItem[] looped =
        [
            new RecipeStageLoop(2, [
                new RecipeStage(p1.Id, StepParamValue.FromNumber(10), "min"),
                new RecipeStage(p2.Id, StepParamValue.FromNumber(20), "min")
            ])
        ];
        var loopTimeline = RecipeTimeline.Build(null, [p1, p2], looped);
        Assert.Equal((3600d, 4), (loopTimeline.TotalDurationSeconds, loopTimeline.Stages.Count));

        // 外部总时长回绕与末尾截断：单轮 30m，外部总时长 75m -> 展开 10,20,10,20,10,5（最后一段 IsClipped = true）。
        RecipeScheduleItem[] cycle30 =
        [
            new RecipeStage(p1.Id, StepParamValue.FromNumber(10), "min"),
            new RecipeStage(p2.Id, StepParamValue.FromNumber(20), "min")
        ];
        var wrap = RecipeTimeline.Build(null, [p1, p2], cycle30, totalDuration: new(StepParamValue.FromNumber(75), "min"));
        Assert.Equal((1800d, 4500d, 4500d, 4500d, false), (
            wrap.CycleDurationSeconds, wrap.TargetDurationSeconds, wrap.TotalDurationSeconds,
            wrap.ExpandedDurationSeconds, wrap.IsTruncated));
        Assert.Equal([600d, 1200d, 600d, 1200d, 600d, 300d], wrap.Stages.Select(s => s.DurationSeconds));
        Assert.Equal([false, false, false, false, false, true], wrap.Stages.Select(s => s.IsClipped));

        // 恰好整除（60m = 2 轮）：无截断标志。
        var exact = RecipeTimeline.Build(null, [p1, p2], cycle30, totalDuration: new(StepParamValue.FromNumber(60), "min"));
        Assert.Equal(4, exact.Stages.Count);
        Assert.All(exact.Stages, s => Assert.False(s.IsClipped));

        // 外部总时长短于单轮（5m < 30m）：第一段即截断。
        var earlyClip = RecipeTimeline.Build(null, [p1, p2], cycle30, totalDuration: new(StepParamValue.FromNumber(5), "min"));
        var only = Assert.Single(earlyClip.Stages);
        Assert.Equal((0d, 300d, true), (only.StartSeconds, only.EndSeconds, only.IsClipped));

        // 超大回绕次数受限于展开上限，IsTruncated = true 且总时长保持精确。
        var capped = RecipeTimeline.Build(null, [p1, p2], cycle30,
            totalDuration: new(StepParamValue.FromNumber(1000), "h"), maxExpandedSegments: 20);
        Assert.True(capped.IsTruncated);
        Assert.Equal(3_600_000d, capped.TotalDurationSeconds);
        Assert.Equal(20, capped.Stages.Count);
    }

    [Fact]
    public void EmptyInvalidZeroCycleAndOverflowStages_DegradeGracefullyWithoutHangOrNaN()
    {
        var empty = RecipeTimeline.Build(null, [], []);
        Assert.Equal((0d, false, 0, false), (empty.TotalDurationSeconds, empty.IsOverflow, empty.InvalidStageCount, empty.HasContent));

        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1");
        // 零时长周期配合外部总时长时不得死循环。
        var zeroCycleWithTarget = RecipeTimeline.Build(null, [pack],
            [new RecipeStage(pack.Id, StepParamValue.InvalidNumber("bad"), "min")],
            totalDuration: new(StepParamValue.FromNumber(10), "min"));
        Assert.Equal((0d, 600d, 1), (zeroCycleWithTarget.CycleDurationSeconds, zeroCycleWithTarget.TotalDurationSeconds, zeroCycleWithTarget.Stages.Count));

        var partial = RecipeTimeline.Build(null, [pack], [
            new RecipeStage(Guid.Empty, StepParamValue.FromNumber(10), "min"),
            new RecipeStage(pack.Id, StepParamValue.InvalidNumber("bad"), "min"),
            new RecipeStage(pack.Id, StepParamValue.FromNumber(30), "s")
        ]);
        Assert.Equal((630d, false, 2), (partial.TotalDurationSeconds, partial.IsOverflow, partial.InvalidStageCount));
        Assert.Equal([false, false, true], partial.Stages.Select(s => s.IsValid));
        Assert.All(partial.Stages, s => Assert.True(double.IsFinite(s.StartSeconds) && double.IsFinite(s.EndSeconds)));

        var overflow = RecipeTimeline.Build(null, [pack], [
            new RecipeStage(pack.Id, StepParamValue.FromNumber(double.MaxValue / 10), "s"),
            new RecipeStage(pack.Id, StepParamValue.FromNumber(double.MaxValue), "s")
        ]);
        Assert.True(overflow.IsOverflow);
        Assert.Equal(0d, overflow.TotalDurationSeconds);
        Assert.All(overflow.Stages, s => Assert.True(double.IsFinite(s.StartSeconds) && double.IsFinite(s.EndSeconds)));
    }
}
