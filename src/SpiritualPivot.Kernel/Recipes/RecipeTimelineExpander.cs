namespace SpiritualPivot.Kernel.Recipes;

/// <summary>有界展开串行时序组、组内循环与双层总时长回绕截断。</summary>
internal static class RecipeTimelineExpander
{
    private const double Epsilon = 1e-9;

    private sealed class ExpandState(int maxSegments)
    {
        public List<RecipeTimelineGroup> Groups { get; } = [];
        public List<RecipeTimelineStage> Stages { get; } = [];
        public int MaxSegments { get; } = maxSegments;
        public int MaxOps { get; } = maxSegments > int.MaxValue / 4 ? int.MaxValue : maxSegments * 4;
        public double Cursor { get; set; }
        public int Emitted { get; set; }
        public int VisitedOps { get; set; }
        public bool IsTruncated { get; set; }
    }

    public static (double ExpandedSeconds, bool IsTruncated, IReadOnlyList<RecipeTimelineGroup> Groups, IReadOnlyList<RecipeTimelineStage> Stages)
        Expand(RecipeTimeline.PlanScan plan, double? outerTarget, int maxSegments)
    {
        var state = new ExpandState(maxSegments);
        if (plan.Groups.Count == 0) return (0, false, state.Groups, state.Stages);

        var canOuterWrap = outerTarget is > 0 && !plan.IsOverflow && plan.RecipeCycleSeconds > 0;
        if (!canOuterWrap)
        {
            double? cap = outerTarget is > 0 ? outerTarget : null;
            foreach (var group in plan.Groups)
            {
                if (state.IsTruncated || (cap is { } lim && state.Cursor >= lim - Epsilon)) break;
                ExpandOneGroup(group, state, outerCap: cap);
            }
            return (state.Cursor, state.IsTruncated, state.Groups, state.Stages);
        }

        while (state.Cursor < outerTarget!.Value - Epsilon && !state.IsTruncated)
        {
            var before = state.Cursor;
            foreach (var group in plan.Groups)
            {
                if (state.IsTruncated || state.Cursor >= outerTarget.Value - Epsilon) break;
                ExpandOneGroup(group, state, outerTarget.Value);
            }
            if (state.Cursor <= before + 1e-12) { state.IsTruncated = true; break; }
        }
        return (state.Cursor, state.IsTruncated, state.Groups, state.Stages);
    }

    private static void ExpandOneGroup(RecipeTimeline.GroupScan group, ExpandState state, double? outerCap)
    {
        if (state.Emitted >= state.MaxSegments || ++state.VisitedOps > state.MaxOps) { state.IsTruncated = true; return; }

        var groupStart = state.Cursor;
        double? groupEndCap = null;
        if (group.GroupTargetSeconds is { } gt)
        {
            if (!double.IsFinite(groupStart + gt)) { state.IsTruncated = true; return; }
            groupEndCap = groupStart + gt;
        }
        double? effectiveCap = (groupEndCap, outerCap) switch
        {
            ({ } g, { } o) => Math.Min(g, o),
            ({ } g, null) => g,
            (null, { } o) => o,
            _ => null
        };

        var canGroupWrap = group.GroupTargetSeconds is > 0 && !group.IsOverflow && group.GroupCycleSeconds > 0 && effectiveCap is not null;
        var hitOuterCap = false;
        if (!canGroupWrap)
        {
            WalkExpand(group.Group.Items, 0, group, state, effectiveCap, ref hitOuterCap);
        }
        else
        {
            var cap = effectiveCap!.Value;
            while (state.Cursor < cap - Epsilon && !state.IsTruncated)
            {
                var before = state.Cursor;
                WalkExpand(group.Group.Items, 0, group, state, cap, ref hitOuterCap);
                if (state.Cursor <= before + 1e-12) { state.IsTruncated = true; break; }
            }
        }

        var groupClipped = outerCap is { } oc && (
            (groupEndCap is { } gc && gc > oc + Epsilon && state.Cursor >= oc - Epsilon)
            || (groupEndCap is null && hitOuterCap));
        state.Groups.Add(new(group.Index, group.Group.Id, group.Name, groupStart, state.Cursor, groupClipped));
    }

    private static void WalkExpand(
        IReadOnlyList<RecipeScheduleItem> items,
        int depth,
        RecipeTimeline.GroupScan group,
        ExpandState state,
        double? cap,
        ref bool hitCap)
    {
        if (depth > RecipeTimeline.DepthLimit || state.IsTruncated) return;
        foreach (var item in items)
        {
            if (state.IsTruncated || hitCap) return;
            if (item is RecipeStageLoop loop)
            {
                if (loop.Count <= 0 || !group.ActiveLoops.Contains(loop)) continue;
                for (var i = 0; i < loop.Count && !state.IsTruncated && !hitCap; i++)
                {
                    if (cap is { } t && state.Cursor >= t - Epsilon) { hitCap = true; return; }
                    WalkExpand(loop.Items, depth + 1, group, state, cap, ref hitCap);
                }
                continue;
            }
            ExpandStage((RecipeStage)item, group, state, cap, ref hitCap);
        }
    }

    private static void ExpandStage(
        RecipeStage stage,
        RecipeTimeline.GroupScan group,
        ExpandState state,
        double? cap,
        ref bool hitCap)
    {
        var meta = group.Stages[stage];
        if (cap is not null && group.GroupCycleSeconds > 0 && meta.UnitSec <= 0) return;
        var repeats = meta.UnitSec > 0 ? Math.Max(1, stage.RepeatCount) : 1;
        for (var i = 0; i < repeats; i++)
        {
            if (cap is { } lim && state.Cursor >= lim - Epsilon) { hitCap = true; return; }
            if (state.Emitted >= state.MaxSegments || ++state.VisitedOps > state.MaxOps) { state.IsTruncated = true; return; }

            var sec = meta.UnitSec;
            var clipped = false;
            var end = state.Cursor + sec;
            if (cap is { } c && sec > (c - state.Cursor) + Epsilon) { end = c; clipped = true; hitCap = true; }
            else if (cap is { } c2 && end > c2) end = c2;
            if (!double.IsFinite(end)) { state.IsTruncated = true; return; }

            state.Stages.Add(new(meta.Index, meta.PackId, meta.PackName, state.Cursor, end, meta.IsValid, meta.RailSummaries, clipped, group.Index));
            state.Emitted++;
            state.Cursor = end;
            if (clipped) return;
        }
    }
}
