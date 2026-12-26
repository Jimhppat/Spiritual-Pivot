using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>纯内核多轨时间轴投影、嵌套循环总时长与边界保护测试。</summary>
public sealed class FlowTimelineTests
{
    [Fact]
    public void SequentialMultiRailTiming_ProjectsPowerLoadAndWaitSegmentsAccurately()
    {
        PlanStep pOn = new("power"), d1 = new("wait"), lOn = new("load"),
            hold = new("wait"), lOff = new("load", true), d2 = new("wait"), pOff = new("power", true);
        var plan = new StepPlan([pOn, d1, lOn, hold, lOff, d2, pOff]);
        var stepParams = new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
        {
            [d1.StepId] = Dur(5, "s"),
            [hold.StepId] = Dur(2, "min"),
            [d2.StepId] = Dur(10, "s")
        };

        var timeline = FlowTimeline.Build(plan, stepParams);
        Assert.Equal((135d, 135d, false, false, 0), (
            timeline.TotalDurationSeconds, timeline.ExpandedDurationSeconds,
            timeline.IsOverflow, timeline.IsTruncated, timeline.UnsetWaitCount));

        Assert.Equal(3, timeline.Waits.Count);
        Assert.Equal([(0d, 5d, "2"), (5d, 125d, "4"), (125d, 135d, "6")],
            timeline.Waits.Select(w => (w.StartSeconds, w.EndSeconds, w.StepNumber)));

        Assert.Equal(["power", "load"], timeline.Tracks.Select(t => t.FunctionCode));
        var powerSeg = Assert.Single(timeline.Tracks[0].Segments);
        var loadSeg = Assert.Single(timeline.Tracks[1].Segments);
        Assert.Equal((0d, 135d, true), (powerSeg.StartSeconds, powerSeg.EndSeconds, powerSeg.IsClosed));
        Assert.Equal((5d, 125d, true), (loadSeg.StartSeconds, loadSeg.EndSeconds, loadSeg.IsClosed));
    }

    [Fact]
    public void NestedLoops_ComputeExactTotalDuration_AndTruncateHugeLoopsSafely()
    {
        PlanStep pOn = new("power"), lOn = new("load"), hold = new("wait"),
            lOff = new("load", true), cool = new("wait"), pOff = new("power", true);
        var plan = new StepPlan([
            pOn,
            new PlanLoop(3, [new PlanLoop(2, [lOn, hold, lOff, cool])]),
            pOff
        ]);
        var stepParams = new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
        {
            [hold.StepId] = Dur(30, "s"),
            [cool.StepId] = Dur(10, "s")
        };

        var exact = FlowTimeline.Build(plan, stepParams);
        Assert.Equal((240d, 240d, false), (exact.TotalDurationSeconds, exact.ExpandedDurationSeconds, exact.IsTruncated));
        Assert.Equal(6, exact.Tracks.Single(t => t.FunctionCode == "load").Segments.Count);

        // 超大循环截断可视化展开，但总时长保持 O(AST) 精确。
        var huge = new StepPlan([new PlanLoop(1000, [lOn, hold, lOff])]);
        var capped = FlowTimeline.Build(huge, stepParams, maxExpandedSegments: 20);
        Assert.True(capped.IsTruncated);
        Assert.False(capped.IsOverflow);
        Assert.Equal(30_000d, capped.TotalDurationSeconds);
        Assert.True(capped.ExpandedDurationSeconds < capped.TotalDurationSeconds);
        Assert.True(capped.Waits.Count + capped.Tracks[0].Segments.Count <= 21);
    }

    [Fact]
    public void ZeroDuration_UnsetWaits_AndExtremeOverflow_StayFiniteAndSafe()
    {
        PlanStep pOn = new("power"), unsetWait = new("wait"), pOff = new("power", true);
        var plan = new StepPlan([pOn, unsetWait, pOff]);
        var timeline = FlowTimeline.Build(plan, new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>());
        Assert.Equal((0d, 0d, 1, false), (timeline.TotalDurationSeconds, timeline.ExpandedDurationSeconds, timeline.UnsetWaitCount, timeline.IsOverflow));
        Assert.True(Assert.Single(timeline.Waits).IsUnset);
        Assert.Equal(0d, Assert.Single(timeline.Tracks[0].Segments).DurationSeconds);

        // 极端时长相乘溢出时安全标记 IsOverflow = true，不产生 NaN/Infinity。
        PlanStep giant = new("wait");
        var overflowPlan = new StepPlan([new PlanLoop(1000, [giant])]);
        var overflowParams = new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
        {
            [giant.StepId] = Dur(double.MaxValue / 10, "s")
        };
        var overflow = FlowTimeline.Build(overflowPlan, overflowParams);
        Assert.True(overflow.IsOverflow);
        Assert.Equal(0d, overflow.TotalDurationSeconds);
        Assert.True(double.IsFinite(overflow.ExpandedDurationSeconds));
    }

    private static IReadOnlyDictionary<string, StepParamValue> Dur(double value, string unit) =>
        new Dictionary<string, StepParamValue>
        {
            [StepParameters.DurationKey] = StepParamValue.FromNumber(value),
            [StepParameters.DurationUnitKey] = StepParamValue.FromText(unit)
        };
}
