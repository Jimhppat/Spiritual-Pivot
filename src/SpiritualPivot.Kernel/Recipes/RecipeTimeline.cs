using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Kernel.Recipes;

/// <summary>时序时间轴中的一条功能轨道（如电源、电子负载）。</summary>
public sealed record RecipeTimelineRail(string FunctionCode, string Category);

/// <summary>时序时间轴中的一个阶段区间及其各轨道参数摘要。</summary>
public sealed record RecipeTimelineStage(
    int Index,
    Guid PackId,
    string PackName,
    double StartSeconds,
    double EndSeconds,
    bool IsValid,
    IReadOnlyDictionary<string, string> RailSummaries,
    bool IsClipped = false)
{
    public double DurationSeconds => EndSeconds - StartSeconds;
}

/// <summary>支持单段重复、嵌套循环与外部总时长回绕截断的多轨时间轴投影。</summary>
public sealed class RecipeTimeline
{
    public const int DefaultMaxExpandedSegments = 500;
    private const int DepthLimit = StepPlanAnalysis.MaxDepth + 2;
    private const double Epsilon = 1e-9;

    private RecipeTimeline(
        double cycleDurationSeconds, double? targetDurationSeconds, double totalDurationSeconds,
        double expandedDurationSeconds, bool isOverflow, bool isTruncated, int invalidStageCount,
        double flowStepDurationSeconds, bool isFlowStepOverflow,
        IReadOnlyList<RecipeTimelineRail> rails, IReadOnlyList<RecipeTimelineStage> stages) =>
        (CycleDurationSeconds, TargetDurationSeconds, TotalDurationSeconds, ExpandedDurationSeconds,
            IsOverflow, IsTruncated, InvalidStageCount, FlowStepDurationSeconds, IsFlowStepOverflow, Rails, Stages) =
        (cycleDurationSeconds, targetDurationSeconds, totalDurationSeconds, expandedDurationSeconds,
            isOverflow, isTruncated, invalidStageCount, flowStepDurationSeconds, isFlowStepOverflow, rails, stages);

    public double CycleDurationSeconds { get; }
    public double? TargetDurationSeconds { get; }
    public double TotalDurationSeconds { get; }
    public double ExpandedDurationSeconds { get; }
    public bool IsOverflow { get; }
    public bool IsTruncated { get; }
    public int InvalidStageCount { get; }
    public double FlowStepDurationSeconds { get; }
    public bool IsFlowStepOverflow { get; }
    public IReadOnlyList<RecipeTimelineRail> Rails { get; }
    public IReadOnlyList<RecipeTimelineStage> Stages { get; }
    public bool HasContent => Stages.Count > 0 || TargetDurationSeconds is > 0;

    public static RecipeTimeline Build(
        TestFlow? flow,
        IReadOnlyList<RecipeParameterPack> packs,
        IReadOnlyList<RecipeScheduleItem> schedule,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>? stepTimings = null,
        RecipeDuration? totalDuration = null,
        int maxExpandedSegments = DefaultMaxExpandedSegments)
    {
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxExpandedSegments, 1);

        var (rails, railSteps) = ExtractRails(flow);
        var packMap = IndexPacks(packs);
        var scan = ScanSchedule(schedule, packMap, rails, railSteps);
        double? target = totalDuration is not null && StepParameters.TryConvertDurationSeconds(totalDuration.Duration, totalDuration.Unit, out var tSec)
            ? tSec : null;

        var expand = ExpandSchedule(schedule, scan, target, maxExpandedSegments);
        var (stepDuration, stepOverflow) = ComputeFlowStepDuration(flow, stepTimings);
        var cycleSec = scan.IsOverflow ? 0 : scan.CycleSeconds;
        var totalSec = target ?? cycleSec;

        return new(cycleSec, target, totalSec, expand.ExpandedSeconds, scan.IsOverflow, expand.IsTruncated,
            scan.InvalidCount, stepDuration, stepOverflow, rails, expand.Stages);
    }

    private sealed record StageMeta(int Index, Guid PackId, string PackName, double UnitSec, bool IsValid, IReadOnlyDictionary<string, string> RailSummaries);

    private sealed class ScanState
    {
        public Dictionary<RecipeStage, StageMeta> Stages { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<RecipeStageLoop> ActiveLoops { get; } = new(ReferenceEqualityComparer.Instance);
        public double CycleSeconds { get; set; }
        public bool IsOverflow { get; set; }
        public int InvalidCount { get; set; }
        public int Sequence { get; set; }
    }

    private static ScanState ScanSchedule(
        IReadOnlyList<RecipeScheduleItem> schedule,
        Dictionary<Guid, RecipeParameterPack> packMap,
        IReadOnlyList<RecipeTimelineRail> rails,
        Dictionary<string, List<Guid>> railSteps)
    {
        var state = new ScanState();
        state.CycleSeconds = ScanItems(schedule, 0, state, packMap, rails, railSteps, out _);
        return state;
    }

    private static double ScanItems(
        IReadOnlyList<RecipeScheduleItem> items,
        int depth,
        ScanState state,
        Dictionary<Guid, RecipeParameterPack> packMap,
        IReadOnlyList<RecipeTimelineRail> rails,
        Dictionary<string, List<Guid>> railSteps,
        out bool hasStage)
    {
        hasStage = false;
        if (depth > DepthLimit) return 0;
        var sum = 0d;
        foreach (var item in items)
        {
            if (item is RecipeStageLoop loop)
            {
                if (loop.Count < 1 || loop.Items.Count == 0) state.InvalidCount++;
                var body = ScanItems(loop.Items, depth + 1, state, packMap, rails, railSteps, out var bodyHasStage);
                if (bodyHasStage) { state.ActiveLoops.Add(loop); hasStage = true; }
                sum = AddDuration(sum, body * Math.Max(0, loop.Count), state);
                continue;
            }
            var stage = (RecipeStage)item;
            hasStage = true;
            var meta = BuildStageMeta(stage, ++state.Sequence, packMap, rails, railSteps);
            state.Stages[stage] = meta;
            if (!meta.IsValid) state.InvalidCount++;
            if (meta.UnitSec > 0 && stage.RepeatCount >= 1)
                sum = AddDuration(sum, meta.UnitSec * stage.RepeatCount, state);
        }
        return sum;
    }

    private static StageMeta BuildStageMeta(
        RecipeStage stage,
        int index,
        Dictionary<Guid, RecipeParameterPack> packMap,
        IReadOnlyList<RecipeTimelineRail> rails,
        Dictionary<string, List<Guid>> railSteps)
    {
        packMap.TryGetValue(stage.PackId, out var pack);
        var packName = pack is not null && !string.IsNullOrWhiteSpace(pack.Name) ? pack.Name.Trim() : "未选参数包";
        var hasDur = StepParameters.TryConvertDurationSeconds(stage.Duration, stage.Unit, out var unitSec);
        var valid = pack is not null && hasDur && stage.RepeatCount >= 1;
        return new(index, stage.PackId, packName, hasDur ? unitSec : 0, valid, BuildRailSummaries(pack, rails, railSteps));
    }

    private sealed class ExpandState(int maxSegments)
    {
        public List<RecipeTimelineStage> Stages { get; } = [];
        public int MaxSegments { get; } = maxSegments;
        public int MaxOps { get; } = maxSegments > int.MaxValue / 4 ? int.MaxValue : maxSegments * 4;
        public double Cursor { get; set; }
        public int Emitted { get; set; }
        public int VisitedOps { get; set; }
        public bool IsTruncated { get; set; }
    }

    private static (double ExpandedSeconds, bool IsTruncated, IReadOnlyList<RecipeTimelineStage> Stages)
        ExpandSchedule(IReadOnlyList<RecipeScheduleItem> schedule, ScanState scan, double? target, int maxSegments)
    {
        var state = new ExpandState(maxSegments);
        var canWrap = target is > 0 && !scan.IsOverflow && scan.CycleSeconds > 0;
        if (!canWrap)
        {
            WalkExpand(schedule, 0, scan, state, target: null);
            return (state.Cursor, state.IsTruncated, state.Stages);
        }

        while (state.Cursor < target!.Value - Epsilon && !state.IsTruncated)
        {
            var before = state.Cursor;
            WalkExpand(schedule, 0, scan, state, target);
            if (state.Cursor <= before + 1e-12) break;
        }
        return (state.Cursor, state.IsTruncated, state.Stages);
    }

    private static void WalkExpand(
        IReadOnlyList<RecipeScheduleItem> items,
        int depth,
        ScanState scan,
        ExpandState state,
        double? target)
    {
        if (depth > DepthLimit || state.IsTruncated) return;
        foreach (var item in items)
        {
            if (state.IsTruncated || (target is { } lim && state.Cursor >= lim - Epsilon)) return;
            if (item is RecipeStageLoop loop)
            {
                if (loop.Count <= 0 || !scan.ActiveLoops.Contains(loop)) continue;
                for (var i = 0; i < loop.Count && !state.IsTruncated; i++)
                {
                    if (target is { } t && state.Cursor >= t - Epsilon) return;
                    WalkExpand(loop.Items, depth + 1, scan, state, target);
                }
                continue;
            }
            ExpandStage((RecipeStage)item, scan.Stages[(RecipeStage)item], state, target);
        }
    }

    private static void ExpandStage(RecipeStage stage, StageMeta meta, ExpandState state, double? target)
    {
        if (target is not null && meta.UnitSec <= 0) return;
        var repeats = meta.UnitSec > 0 ? Math.Max(1, stage.RepeatCount) : 1;
        for (var i = 0; i < repeats; i++)
        {
            if (target is { } lim && state.Cursor >= lim - Epsilon) return;
            if (state.Emitted >= state.MaxSegments || ++state.VisitedOps > state.MaxOps) { state.IsTruncated = true; return; }

            var sec = meta.UnitSec;
            var clipped = false;
            var end = state.Cursor + sec;
            if (target is { } cap && sec > (cap - state.Cursor) + Epsilon) { end = cap; clipped = true; }
            else if (target is { } cap2 && end > cap2) end = cap2;
            if (!double.IsFinite(end)) { state.IsTruncated = true; return; }

            state.Stages.Add(new(meta.Index, meta.PackId, meta.PackName, state.Cursor, end, meta.IsValid, meta.RailSummaries, clipped));
            state.Emitted++;
            state.Cursor = end;
            if (clipped) return;
        }
    }

    private static double AddDuration(double current, double delta, ScanState state)
    {
        var next = current + delta;
        if (double.IsFinite(delta) && double.IsFinite(next)) return next;
        state.IsOverflow = true;
        return 0;
    }

    private static (double Seconds, bool IsOverflow) ComputeFlowStepDuration(
        TestFlow? flow, IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>? stepTimings)
    {
        if (flow is null || stepTimings is not { Count: > 0 }) return (0, false);
        var flowTimeline = FlowTimeline.Build(flow.Plan, stepTimings);
        return (flowTimeline.TotalDurationSeconds, flowTimeline.IsOverflow);
    }

    private static (IReadOnlyList<RecipeTimelineRail> Rails, Dictionary<string, List<Guid>> RailSteps) ExtractRails(TestFlow? flow)
    {
        var stepsByCode = new Dictionary<string, List<Guid>>(StringComparer.Ordinal);
        if (flow is not null)
        {
            foreach (var step in flow.Plan.ModuleParameterSteps())
            {
                if (FlowFunctions.Find(step.FunctionCode) is not { IsPair: true }) continue;
                if (!stepsByCode.TryGetValue(step.FunctionCode, out var list)) stepsByCode[step.FunctionCode] = list = [];
                list.Add(step.StepId);
            }
        }
        RecipeTimelineRail[] rails = [.. FlowFunctions.All.Where(fn => fn.IsPair && flow is not null && flow.Plan.Uses(fn.Code))
            .Select(fn => new RecipeTimelineRail(fn.Code, fn.Category))];
        return (rails, stepsByCode);
    }

    private static Dictionary<Guid, RecipeParameterPack> IndexPacks(IReadOnlyList<RecipeParameterPack> packs)
    {
        var map = new Dictionary<Guid, RecipeParameterPack>(packs.Count);
        foreach (var pack in packs) if (pack.Id != Guid.Empty) map.TryAdd(pack.Id, pack);
        return map;
    }

    private static Dictionary<string, string> BuildRailSummaries(
        RecipeParameterPack? pack, IReadOnlyList<RecipeTimelineRail> rails, Dictionary<string, List<Guid>> railSteps)
    {
        var summaries = new Dictionary<string, string>(StringComparer.Ordinal);
        if (pack is null) return summaries;
        foreach (var rail in rails)
        {
            if (!railSteps.TryGetValue(rail.FunctionCode, out var ids)) continue;
            var parts = new List<string>(ids.Count);
            foreach (var stepId in ids)
            {
                if (!pack.StepParams.TryGetValue(stepId, out var values) || values.Count == 0) continue;
                var text = StepParameters.FormatSummary(rail.FunctionCode, isEnd: false, values);
                if (text.Length > 0) parts.Add(text);
            }
            if (parts.Count > 0) summaries[rail.FunctionCode] = string.Join(" / ", parts);
        }
        return summaries;
    }
}
