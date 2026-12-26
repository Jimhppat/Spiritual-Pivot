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
    IReadOnlyDictionary<string, string> RailSummaries)
{
    public double DurationSeconds => EndSeconds - StartSeconds;
}

/// <summary>按配方时序阶段与步骤时长投影的多轨运行时间轴。</summary>
public sealed class RecipeTimeline
{
    private RecipeTimeline(
        double totalDurationSeconds,
        bool isOverflow,
        int invalidStageCount,
        double flowStepDurationSeconds,
        bool isFlowStepOverflow,
        IReadOnlyList<RecipeTimelineRail> rails,
        IReadOnlyList<RecipeTimelineStage> stages)
    {
        TotalDurationSeconds = totalDurationSeconds;
        IsOverflow = isOverflow;
        InvalidStageCount = invalidStageCount;
        FlowStepDurationSeconds = flowStepDurationSeconds;
        IsFlowStepOverflow = isFlowStepOverflow;
        Rails = rails;
        Stages = stages;
    }

    public double TotalDurationSeconds { get; }
    public bool IsOverflow { get; }
    public int InvalidStageCount { get; }
    public double FlowStepDurationSeconds { get; }
    public bool IsFlowStepOverflow { get; }
    public IReadOnlyList<RecipeTimelineRail> Rails { get; }
    public IReadOnlyList<RecipeTimelineStage> Stages { get; }
    public bool HasContent => Stages.Count > 0;

    public static RecipeTimeline Build(
        TestFlow? flow,
        IReadOnlyList<RecipeParameterPack> packs,
        IReadOnlyList<RecipeStage> stages,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>? stepTimings = null)
    {
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(stages);

        var (rails, railSteps) = ExtractRails(flow);
        var packMap = IndexPacks(packs);
        var builtStages = new List<RecipeTimelineStage>(stages.Count);
        var cursor = 0d;
        var isOverflow = false;
        var invalidCount = 0;

        for (var i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            packMap.TryGetValue(stage.PackId, out var pack);
            var packName = pack is not null && !string.IsNullOrWhiteSpace(pack.Name)
                ? pack.Name.Trim()
                : "未选参数包";
            var hasDur = StepParameters.TryConvertDurationSeconds(stage.Duration, stage.Unit, out var sec);
            if (!hasDur) sec = 0;
            else if (!double.IsFinite(cursor + sec)) { isOverflow = true; sec = 0; }

            var valid = pack is not null && hasDur && !isOverflow;
            if (!valid) invalidCount++;
            var summaries = BuildRailSummaries(pack, rails, railSteps);
            builtStages.Add(new(i + 1, stage.PackId, packName, cursor, cursor + sec, valid, summaries));
            cursor += sec;
        }

        var (stepDuration, stepOverflow) = ComputeFlowStepDuration(flow, stepTimings);
        return new(isOverflow ? 0 : cursor, isOverflow, invalidCount, stepDuration, stepOverflow, rails, builtStages);
    }

    private static (double Seconds, bool IsOverflow) ComputeFlowStepDuration(
        TestFlow? flow,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>? stepTimings)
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
                if (!stepsByCode.TryGetValue(step.FunctionCode, out var list))
                    stepsByCode[step.FunctionCode] = list = [];
                list.Add(step.StepId);
            }
        }

        var rails = new List<RecipeTimelineRail>();
        foreach (var fn in FlowFunctions.All)
        {
            if (fn.IsPair && flow is not null && flow.Plan.Uses(fn.Code))
                rails.Add(new(fn.Code, fn.Category));
        }
        return (rails, stepsByCode);
    }

    private static Dictionary<Guid, RecipeParameterPack> IndexPacks(IReadOnlyList<RecipeParameterPack> packs)
    {
        var map = new Dictionary<Guid, RecipeParameterPack>(packs.Count);
        foreach (var pack in packs)
            if (pack.Id != Guid.Empty) map.TryAdd(pack.Id, pack);
        return map;
    }

    private static Dictionary<string, string> BuildRailSummaries(
        RecipeParameterPack? pack,
        IReadOnlyList<RecipeTimelineRail> rails,
        Dictionary<string, List<Guid>> railSteps)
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
