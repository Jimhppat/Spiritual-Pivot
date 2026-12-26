using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>纯内核多轨时间轴投影、嵌套循环总时长与边界保护测试。</summary>
public sealed class FlowTimelineTests
{
    [Fact]
    public void SequentialMultiRailTiming_ProjectsPowerLoadAndMillisecondDelaysAccurately()
    {
        PlanStep plcOn = new("plc"),
            pOn = new("power"),
            d1 = Wait(500, "ms"),
            lOn = new("load"),
            hold = new("hold"),
            d2 = Wait(1.5, "s"),
            lOff = new("load", true),
            pOff = new("power", true),
            plcOff = new("plc", true);
        var plan = new StepPlan([plcOn, pOn, d1, lOn, hold, d2, lOff, pOff, plcOff]);

        var timeline = FlowTimeline.Build(plan);
        Assert.Equal((2d, 2d, false, false, 0), (
            timeline.TotalDurationSeconds, timeline.ExpandedDurationSeconds,
            timeline.IsOverflow, timeline.IsTruncated, timeline.UnsetWaitCount));

        Assert.Equal(2, timeline.Waits.Count);
        Assert.Equal([(0d, 0.5d, "3"), (0.5d, 2d, "6")],
            timeline.Waits.Select(w => (w.StartSeconds, w.EndSeconds, w.StepNumber)));

        Assert.Equal(["power", "load", "plc"], timeline.Tracks.Select(t => t.FunctionCode));
        var powerSeg = Assert.Single(timeline.Tracks[0].Segments);
        var loadSeg = Assert.Single(timeline.Tracks[1].Segments);
        var plcSeg = Assert.Single(timeline.Tracks[2].Segments);
        Assert.Equal((0d, 2d, true), (powerSeg.StartSeconds, powerSeg.EndSeconds, powerSeg.IsClosed));
        Assert.Equal((0.5d, 2d, true), (loadSeg.StartSeconds, loadSeg.EndSeconds, loadSeg.IsClosed));
        Assert.Equal((0d, 2d, true), (plcSeg.StartSeconds, plcSeg.EndSeconds, plcSeg.IsClosed));
    }

    [Fact]
    public void NestedLoops_ComputeExactTotalDuration_AndTruncateHugeLoopsSafely()
    {
        PlanStep pOn = new("power"), lOn = new("load"), hold = Wait(30, "s"),
            lOff = new("load", true), cool = Wait(10, "s"), pOff = new("power", true);
        var plan = new StepPlan([
            pOn,
            new PlanLoop(3, [new PlanLoop(2, [lOn, hold, lOff, cool])]),
            pOff
        ]);

        var exact = FlowTimeline.Build(plan);
        Assert.Equal((240d, 240d, false), (exact.TotalDurationSeconds, exact.ExpandedDurationSeconds, exact.IsTruncated));
        Assert.Equal(6, exact.Tracks.Single(t => t.FunctionCode == "load").Segments.Count);

        // 超大循环截断可视化展开，但总时长保持 O(AST) 精确。
        var huge = new StepPlan([new PlanLoop(1000, [lOn, hold, lOff])]);
        var capped = FlowTimeline.Build(huge, maxExpandedSegments: 20);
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
        var timeline = FlowTimeline.Build(plan);
        Assert.Equal((0d, 0d, 1, false), (timeline.TotalDurationSeconds, timeline.ExpandedDurationSeconds, timeline.UnsetWaitCount, timeline.IsOverflow));
        Assert.True(Assert.Single(timeline.Waits).IsUnset);
        Assert.Equal(0d, Assert.Single(timeline.Tracks[0].Segments).DurationSeconds);

        // 极端时长相乘溢出时安全标记 IsOverflow = true，不产生 NaN/Infinity。
        PlanStep giant = Wait(double.MaxValue / 10, "s");
        var overflowPlan = new StepPlan([new PlanLoop(1000, [giant])]);
        var overflow = FlowTimeline.Build(overflowPlan);
        Assert.True(overflow.IsOverflow);
        Assert.Equal(0d, overflow.TotalDurationSeconds);
        Assert.True(double.IsFinite(overflow.ExpandedDurationSeconds));
    }

    private static PlanStep Wait(double value, string unit) =>
        new("wait", delay: new(StepParamValue.FromNumber(value), unit));
}
