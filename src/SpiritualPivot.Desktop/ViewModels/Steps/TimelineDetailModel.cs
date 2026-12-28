using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>时间轴详情窗体中单个硬件模块参数项。</summary>
public sealed record TimelineParamEntry(string Label, string Value);

/// <summary>时间轴节点上单个模块步骤的完整参数卡片。</summary>
public sealed record TimelineModuleDetail(
    string StepBadge,
    string FunctionCode,
    IReadOnlyList<TimelineParamEntry> Entries,
    bool HasEntries);

/// <summary>时间轴节点对应绑定流程的一条执行动作。</summary>
public sealed record TimelineActionStep(
    string Phase,
    string Number,
    string Summary,
    bool IsHold,
    bool IsDelay,
    bool IsLoop);

/// <summary>运行时间轴中单个展开节点的完整只读信息。</summary>
public sealed class TimelineNodeDetail : EditNode
{
    public TimelineNodeDetail(
        int occurrenceIndex,
        int groupIndex,
        string groupName,
        RecipeTimelineStage stage,
        IReadOnlyList<TimelineModuleDetail> moduleDetails,
        IReadOnlyList<TimelineActionStep> flowActions)
    {
        OccurrenceIndex = occurrenceIndex;
        GroupIndex = groupIndex;
        GroupName = groupName;
        StageIndex = stage.Index;
        PackId = stage.PackId;
        PackName = stage.PackName;
        StartSeconds = stage.StartSeconds;
        EndSeconds = stage.EndSeconds;
        DurationSeconds = stage.DurationSeconds;
        IsValid = stage.IsValid;
        IsClipped = stage.IsClipped;
        ModuleDetails = moduleDetails;
        FlowActions = flowActions;
    }

    public int OccurrenceIndex { get; }
    public string SequenceBadge => $"#{OccurrenceIndex + 1}";
    public int GroupIndex { get; }
    public string GroupName { get; }
    public string GroupBadge => $"组{GroupIndex} · {GroupName}";
    public int StageIndex { get; }
    public string StageBadge => $"阶段 #{StageIndex}";
    public Guid PackId { get; }
    public string PackName { get; }
    public double StartSeconds { get; }
    public double EndSeconds { get; }
    public double DurationSeconds { get; }
    public string TimeRangeText => $"{StepParameters.FormatDuration(StartSeconds)} → {StepParameters.FormatDuration(EndSeconds)}";
    public string DurationText => StepParameters.FormatDuration(DurationSeconds);
    public bool IsValid { get; }
    public bool IsClipped { get; }
    public string StatusBadge => !IsValid ? "待修正" : IsClipped ? "已截断" : "";
    public bool HasStatusBadge => StatusBadge.Length > 0;
    public bool IsSelected { get; private set; }
    public IReadOnlyList<TimelineModuleDetail> ModuleDetails { get; }
    public bool HasModuleDetails => ModuleDetails.Count > 0;
    public IReadOnlyList<TimelineActionStep> FlowActions { get; }
    public bool HasFlowActions => FlowActions.Count > 0;

    internal void SetSelected(bool selected)
    {
        if (IsSelected == selected) return;
        IsSelected = selected;
        Notify(nameof(IsSelected));
    }
}

/// <summary>由时间轴、参数包与绑定流程构造完整节点详情列表。</summary>
internal static class TimelineDetailBuilder
{
    public static IReadOnlyList<TimelineNodeDetail> BuildNodes(
        TestFlow? flow,
        IReadOnlyList<RecipeParameterPack> packs,
        RecipeTimeline? timeline)
    {
        if (timeline is null || timeline.Stages.Count == 0) return [];
        var packMap = IndexPacks(packs);
        var groupNames = IndexGroupNames(timeline.Groups);
        var moduleSteps = flow?.Plan.ParameterSteps() ?? [];
        var packDetailCache = new Dictionary<Guid, (IReadOnlyList<TimelineModuleDetail> Modules, IReadOnlyList<TimelineActionStep> Actions)>();
        var nodes = new List<TimelineNodeDetail>(timeline.Stages.Count);

        for (var i = 0; i < timeline.Stages.Count; i++)
        {
            var stage = timeline.Stages[i];
            var pack = packMap.GetValueOrDefault(stage.PackId);
            var cacheKey = pack?.Id ?? Guid.Empty;
            if (!packDetailCache.TryGetValue(cacheKey, out var cached))
            {
                cached = (BuildModules(moduleSteps, pack), flow is not null ? BuildFlowActions(flow.Plan, pack) : []);
                packDetailCache[cacheKey] = cached;
            }
            var groupName = groupNames.GetValueOrDefault(stage.GroupIndex) ?? $"时序组 {stage.GroupIndex}";
            nodes.Add(new(i, stage.GroupIndex, groupName, stage, cached.Modules, cached.Actions));
        }
        return nodes;
    }

    private static Dictionary<Guid, RecipeParameterPack> IndexPacks(IReadOnlyList<RecipeParameterPack> packs)
    {
        var map = new Dictionary<Guid, RecipeParameterPack>();
        foreach (var pack in packs) map.TryAdd(pack.Id, pack);
        return map;
    }

    private static Dictionary<int, string> IndexGroupNames(IReadOnlyList<RecipeTimelineGroup> groups)
    {
        var map = new Dictionary<int, string>();
        foreach (var group in groups) map.TryAdd(group.Index, group.GroupName);
        return map;
    }

    private static IReadOnlyList<TimelineModuleDetail> BuildModules(
        IReadOnlyList<FlowParameterStep> moduleSteps,
        RecipeParameterPack? pack)
    {
        if (moduleSteps.Count == 0) return [];
        var result = new List<TimelineModuleDetail>(moduleSteps.Count);
        foreach (var step in moduleSteps)
        {
            var values = pack is not null && pack.StepParams.TryGetValue(step.StepId, out var map) ? map : null;
            var entries = BuildParamEntries(step.FunctionCode, values);
            result.Add(new($"#{step.StepNumber} {step.DisplayName}", step.FunctionCode, entries, entries.Count > 0));
        }
        return result;
    }

    private static IReadOnlyList<TimelineParamEntry> BuildParamEntries(
        string functionCode,
        IReadOnlyDictionary<string, StepParamValue>? values)
    {
        if (values is null || values.Count == 0) return [];
        var modeCode = values.TryGetValue(StepParameters.LoadModeKey, out var m) && !m.IsNumber ? m.Text : null;
        var entries = new List<TimelineParamEntry>();
        foreach (var spec in StepParameters.Of(functionCode, isEnd: false))
        {
            if (!values.TryGetValue(spec.Key, out var value)) continue;
            var formatted = FormatParamValue(functionCode, spec, value, modeCode);
            if (formatted.Length > 0) entries.Add(new(spec.Label, formatted));
        }
        return entries;
    }

    private static string FormatParamValue(string functionCode, StepParamSpec spec, StepParamValue value, string? modeCode)
    {
        if (spec.Kind == StepParamKind.Choice)
        {
            var code = value.Text ?? "";
            return spec.Choices?.FirstOrDefault(c => c.Code == code)?.Label ?? code;
        }
        var raw = StepParamEdit.FormatRaw(value) ?? "";
        if (raw.Length == 0) return "";
        var unit = StepParameters.UnitOf(functionCode, spec, modeCode);
        return unit.Length > 0 ? $"{raw} {unit}" : raw;
    }

    private static IReadOnlyList<TimelineActionStep> BuildFlowActions(StepPlan plan, RecipeParameterPack? pack)
    {
        var actions = new List<TimelineActionStep>();
        var number = 0;
        var phases = plan.SplitPhases();
        if (phases.Hold is null)
        {
            AppendActions(phases.Startup, "流程", 0, pack, actions, ref number);
            return actions;
        }
        AppendActions(phases.Startup, "启动", 0, pack, actions, ref number);
        AppendStep(phases.Hold, "驻留", 0, pack, actions, ref number);
        AppendActions(phases.Teardown, "收尾", 0, pack, actions, ref number);
        return actions;
    }

    private static void AppendActions(
        IReadOnlyList<PlanItem> items,
        string phase,
        int depth,
        RecipeParameterPack? pack,
        List<TimelineActionStep> actions,
        ref int number)
    {
        foreach (var item in items)
        {
            if (item is PlanLoop loop)
            {
                actions.Add(new(phase, "", $"{new string(' ', depth * 2)}循环 {loop.Count} 次", IsHold: false, IsDelay: false, IsLoop: true));
                AppendActions(loop.Items, phase, depth + 1, pack, actions, ref number);
                continue;
            }
            AppendStep((PlanStep)item, phase, depth, pack, actions, ref number);
        }
    }

    private static void AppendStep(
        PlanStep step,
        string phase,
        int depth,
        RecipeParameterPack? pack,
        List<TimelineActionStep> actions,
        ref int number)
    {
        var indent = new string(' ', depth * 2);
        var display = FlowFunctions.DescribeStep(step.FunctionCode, step.IsEnd, step.Contactor);
        var isHold = FlowFunctions.IsHold(step.FunctionCode) && !step.IsEnd;
        var isDelay = FlowFunctions.IsTiming(step.FunctionCode) && !step.IsEnd;
        var summary = FormatActionSummary(indent, display, step, pack);
        actions.Add(new(phase, $"{++number}", summary, isHold, isDelay, IsLoop: false));
    }

    private static string FormatActionSummary(string indent, string display, PlanStep step, RecipeParameterPack? pack)
    {
        if (FlowFunctions.IsHold(step.FunctionCode) && !step.IsEnd) return $"{indent}{display} · 按时序计时";
        if (FlowFunctions.IsTiming(step.FunctionCode) && !step.IsEnd)
        {
            return step.Delay is { } delay && StepParameters.TryConvertDelaySeconds(delay.Duration, delay.Unit, out var sec)
                ? $"{indent}{display} · {StepParameters.FormatDuration(sec)}"
                : $"{indent}{display}";
        }
        if (step.IsEnd || pack is null || !pack.StepParams.TryGetValue(step.StepId, out var values) || values.Count == 0)
            return $"{indent}{display}";
        var detail = StepParameters.FormatSummary(step.FunctionCode, isEnd: false, values);
        return detail.Length > 0 ? $"{indent}{display} · {detail}" : $"{indent}{display}";
    }
}
