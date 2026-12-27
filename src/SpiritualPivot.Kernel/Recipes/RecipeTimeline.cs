using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Kernel.Recipes;

/// <summary>时序时间轴中的一条功能轨道（如电源、电子负载）。</summary>
public sealed record RecipeTimelineRail(string FunctionCode, string Category);

/// <summary>时序时间轴中的一个串行时序组区间。</summary>
public sealed record RecipeTimelineGroup(
    int Index,
    Guid GroupId,
    string GroupName,
    double StartSeconds,
    double EndSeconds,
    bool IsClipped = false)
{
    public double DurationSeconds => EndSeconds - StartSeconds;
}

/// <summary>时序时间轴中的一个阶段区间及其各轨道参数摘要。</summary>
public sealed record RecipeTimelineStage(
    int Index,
    Guid PackId,
    string PackName,
    double StartSeconds,
    double EndSeconds,
    bool IsValid,
    IReadOnlyDictionary<string, string> RailSummaries,
    bool IsClipped = false,
    int GroupIndex = 1)
{
    public double DurationSeconds => EndSeconds - StartSeconds;
}

/// <summary>支持串行时序组、循环与双层总时长截断的多轨时间轴。</summary>
public sealed class RecipeTimeline
{
    public const int DefaultMaxExpandedSegments = 500;
    internal const int DepthLimit = StepPlanAnalysis.MaxDepth + 2;

    private RecipeTimeline(
        double cycleDurationSeconds, double? targetDurationSeconds, double totalDurationSeconds,
        double expandedDurationSeconds, bool isOverflow, bool isTruncated, int invalidStageCount,
        double flowStepDurationSeconds, bool isFlowStepOverflow,
        IReadOnlyList<RecipeTimelineRail> rails,
        IReadOnlyList<RecipeTimelineGroup> groups,
        IReadOnlyList<RecipeTimelineStage> stages) =>
        (CycleDurationSeconds, TargetDurationSeconds, TotalDurationSeconds, ExpandedDurationSeconds,
            IsOverflow, IsTruncated, InvalidStageCount, FlowStepDurationSeconds, IsFlowStepOverflow, Rails, Groups, Stages) =
        (cycleDurationSeconds, targetDurationSeconds, totalDurationSeconds, expandedDurationSeconds,
            isOverflow, isTruncated, invalidStageCount, flowStepDurationSeconds, isFlowStepOverflow, rails, groups, stages);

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
    public IReadOnlyList<RecipeTimelineGroup> Groups { get; }
    public IReadOnlyList<RecipeTimelineStage> Stages { get; }
    public bool HasContent => Groups.Count > 0 || Stages.Count > 0 || TargetDurationSeconds is > 0;

    public static RecipeTimeline Build(
        TestFlow? flow,
        IReadOnlyList<RecipeParameterPack> packs,
        IReadOnlyList<RecipeScheduleGroup> groups,
        RecipeDuration? totalDuration = null,
        int maxExpandedSegments = DefaultMaxExpandedSegments)
    {
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxExpandedSegments, 1);

        var (rails, railSteps) = ExtractRails(flow);
        var packMap = IndexPacks(packs);
        var scan = ScanGroups(groups, packMap, rails, railSteps);
        double? outerTarget = totalDuration is not null
            && StepParameters.TryConvertDurationSeconds(totalDuration.Duration, totalDuration.Unit, out var tSec)
            ? tSec : null;

        var expand = RecipeTimelineExpander.Expand(scan, outerTarget, maxExpandedSegments);
        var (stepDuration, stepOverflow) = ComputeFlowStepDuration(flow);
        var cycleSec = scan.IsOverflow ? 0 : scan.RecipeCycleSeconds;
        var totalSec = outerTarget ?? cycleSec;

        return new(cycleSec, outerTarget, totalSec, expand.ExpandedSeconds, scan.IsOverflow, expand.IsTruncated,
            scan.InvalidCount, stepDuration, stepOverflow, rails, expand.Groups, expand.Stages);
    }

    internal sealed record StageMeta(int Index, Guid PackId, string PackName, double UnitSec, bool IsValid, IReadOnlyDictionary<string, string> RailSummaries);

    internal sealed class GroupScan(int index, RecipeScheduleGroup group)
    {
        public int Index { get; } = index;
        public RecipeScheduleGroup Group { get; } = group;
        public string Name { get; } = string.IsNullOrWhiteSpace(group.Name) ? $"时序组 {index}" : group.Name.Trim();
        public Dictionary<RecipeStage, StageMeta> Stages { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<RecipeStageLoop> ActiveLoops { get; } = new(ReferenceEqualityComparer.Instance);
        public double GroupCycleSeconds { get; set; }
        public double? GroupTargetSeconds { get; set; }
        public double EffectiveSeconds { get; set; }
        public bool IsOverflow { get; set; }
        public int InvalidCount { get; set; }
        public int Sequence { get; set; }
    }

    internal sealed class PlanScan
    {
        public List<GroupScan> Groups { get; } = [];
        public double RecipeCycleSeconds { get; set; }
        public bool IsOverflow { get; set; }
        public int InvalidCount { get; set; }
    }

    private static readonly IReadOnlyDictionary<string, string> EmptySummaries =
        new Dictionary<string, string>(StringComparer.Ordinal).AsReadOnly();

    private static PlanScan ScanGroups(
        IReadOnlyList<RecipeScheduleGroup> groups,
        Dictionary<Guid, RecipeParameterPack> packMap,
        IReadOnlyList<RecipeTimelineRail> rails,
        Dictionary<string, List<Guid>> railSteps)
    {
        var summaryCache = new Dictionary<Guid, IReadOnlyDictionary<string, string>>(packMap.Count);
        var plan = new PlanScan();
        for (var i = 0; i < groups.Count; i++)
        {
            var gScan = new GroupScan(i + 1, groups[i]);
            if (groups[i].Items.Count == 0) gScan.InvalidCount++;
            gScan.GroupCycleSeconds = ScanItems(groups[i].Items, 0, gScan, packMap, rails, railSteps, summaryCache, out _);
            if (groups[i].TotalDuration is { } gd && StepParameters.TryConvertDurationSeconds(gd.Duration, gd.Unit, out var gTarget))
                gScan.GroupTargetSeconds = gTarget;
            gScan.EffectiveSeconds = gScan.GroupCycleSeconds > 0 || gScan.IsOverflow
                ? (gScan.GroupTargetSeconds ?? (gScan.IsOverflow ? 0 : gScan.GroupCycleSeconds))
                : 0;

            plan.Groups.Add(gScan);
            plan.InvalidCount += gScan.InvalidCount;
            if (gScan.GroupTargetSeconds is null && gScan.IsOverflow) plan.IsOverflow = true;
            else if (!double.IsFinite(plan.RecipeCycleSeconds + gScan.EffectiveSeconds)) { plan.IsOverflow = true; plan.RecipeCycleSeconds = 0; }
            else plan.RecipeCycleSeconds += gScan.EffectiveSeconds;
        }
        return plan;
    }

    private static double ScanItems(
        IReadOnlyList<RecipeScheduleItem> items, int depth, GroupScan state,
        Dictionary<Guid, RecipeParameterPack> packMap, IReadOnlyList<RecipeTimelineRail> rails,
        Dictionary<string, List<Guid>> railSteps, Dictionary<Guid, IReadOnlyDictionary<string, string>> summaryCache, out bool hasStage)
    {
        hasStage = false;
        if (depth > DepthLimit) return 0;
        var sum = 0d;
        foreach (var item in items)
        {
            if (item is RecipeStageLoop loop)
            {
                if (loop.Count < 1 || loop.Items.Count == 0) state.InvalidCount++;
                var body = ScanItems(loop.Items, depth + 1, state, packMap, rails, railSteps, summaryCache, out var bodyHasStage);
                if (bodyHasStage) { state.ActiveLoops.Add(loop); hasStage = true; }
                sum = AddDuration(sum, body * Math.Max(0, loop.Count), state);
                continue;
            }
            var stage = (RecipeStage)item;
            hasStage = true;
            packMap.TryGetValue(stage.PackId, out var pack);
            var packName = pack is not null && !string.IsNullOrWhiteSpace(pack.Name) ? pack.Name.Trim() : "未选参数包";
            var hasDur = StepParameters.TryConvertDurationSeconds(stage.Duration, stage.Unit, out var unitSec);
            var valid = pack is not null && hasDur && stage.RepeatCount >= 1;
            var meta = new StageMeta(++state.Sequence, stage.PackId, packName, hasDur ? unitSec : 0, valid, GetRailSummaries(pack, rails, railSteps, summaryCache));
            state.Stages[stage] = meta;
            if (!valid) state.InvalidCount++;
            if (meta.UnitSec > 0 && stage.RepeatCount >= 1) sum = AddDuration(sum, meta.UnitSec * stage.RepeatCount, state);
        }
        return sum;
    }

    private static double AddDuration(double current, double delta, GroupScan state)
    {
        var next = current + delta;
        if (double.IsFinite(delta) && double.IsFinite(next)) return next;
        state.IsOverflow = true;
        return 0;
    }

    private static (double Seconds, bool IsOverflow) ComputeFlowStepDuration(TestFlow? flow) =>
        flow is null ? (0, false) : FlowTimeline.MeasureDuration(flow.Plan);

    private static (IReadOnlyList<RecipeTimelineRail> Rails, Dictionary<string, List<Guid>> RailSteps) ExtractRails(TestFlow? flow)
    {
        var stepsByCode = new Dictionary<string, List<Guid>>(StringComparer.Ordinal);
        if (flow is not null)
        {
            foreach (var step in flow.Plan.ParameterSteps())
            {
                if (FlowFunctions.Find(step.FunctionCode) is not { IsPair: true }) continue;
                if (!stepsByCode.TryGetValue(step.FunctionCode, out var list)) stepsByCode[step.FunctionCode] = list = [];
                list.Add(step.StepId);
            }
        }
        var rails = new List<RecipeTimelineRail>();
        if (flow is not null)
        {
            foreach (var fn in FlowFunctions.All.Where(fn => fn.IsPair))
            {
                if (!FlowFunctions.IsPlc(fn.Code))
                {
                    if (flow.Plan.Uses(fn.Code)) rails.Add(new(fn.Code, fn.Category));
                    continue;
                }
                foreach (var ct in flow.Plan.UsedPlcContactors())
                    rails.Add(new(FlowFunctions.PairKey(fn.Code, ct.Code), $"PLC·{ct.Label}"));
            }
        }
        return (rails, stepsByCode);
    }

    private static Dictionary<Guid, RecipeParameterPack> IndexPacks(IReadOnlyList<RecipeParameterPack> packs)
    {
        var map = new Dictionary<Guid, RecipeParameterPack>(packs.Count);
        foreach (var pack in packs) if (pack.Id != Guid.Empty) map.TryAdd(pack.Id, pack);
        return map;
    }

    private static IReadOnlyDictionary<string, string> GetRailSummaries(
        RecipeParameterPack? pack,
        IReadOnlyList<RecipeTimelineRail> rails,
        Dictionary<string, List<Guid>> railSteps,
        Dictionary<Guid, IReadOnlyDictionary<string, string>> cache)
    {
        if (pack is null) return EmptySummaries;
        if (cache.TryGetValue(pack.Id, out var cached)) return cached;
        var built = BuildRailSummaries(pack, rails, railSteps);
        cache[pack.Id] = built;
        return built;
    }

    private static IReadOnlyDictionary<string, string> BuildRailSummaries(
        RecipeParameterPack pack, IReadOnlyList<RecipeTimelineRail> rails, Dictionary<string, List<Guid>> railSteps)
    {
        var summaries = new Dictionary<string, string>(StringComparer.Ordinal);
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
        return summaries.Count == 0 ? EmptySummaries : summaries.AsReadOnly();
    }
}
