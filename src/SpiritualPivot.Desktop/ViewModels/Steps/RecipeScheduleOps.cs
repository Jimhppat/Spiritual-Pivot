using System.Globalization;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>参数包与时序组命名、步骤同步、错误映射与摘要辅助方法。</summary>
internal static class RecipeScheduleOps
{
    internal static IReadOnlyList<string> DurationUnitLabels { get; } =
        [.. StepParameters.DurationUnitChoices.Select(choice => choice.Label)];

    public static IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> CopyNonEmpty(
        Dictionary<Guid, Dictionary<string, StepParamValue>> store) =>
        store.Where(e => e.Value.Count > 0)
            .ToDictionary(
                e => e.Key,
                e => (IReadOnlyDictionary<string, StepParamValue>)new Dictionary<string, StepParamValue>(e.Value, StringComparer.Ordinal));

    public static void SyncCardToStore(
        Dictionary<Guid, Dictionary<string, StepParamValue>> store,
        Dictionary<Guid, Dictionary<string, StepParamValue>> extraParams,
        StepParamCard card)
    {
        var map = extraParams.TryGetValue(card.StepId, out var extra)
            ? new Dictionary<string, StepParamValue>(extra, StringComparer.Ordinal)
            : new Dictionary<string, StepParamValue>(StringComparer.Ordinal);
        foreach (var param in card.Params)
            if (param.ToValue() is { } value) map[param.Key] = value;

        if (map.Count == 0) store.Remove(card.StepId);
        else store[card.StepId] = map;
    }

    public static RecipeDuration? ParseOptionalDuration(string? text, string unitCode)
    {
        var trimmed = text?.Trim() ?? "";
        if (trimmed.Length == 0) return null;
        var value = double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var num) && double.IsFinite(num)
            ? StepParamValue.FromNumber(num)
            : StepParamValue.InvalidNumber(trimmed);
        return new(value, unitCode);
    }

    public static (string? Text, int UnitIndex) ReadDurationFields(RecipeDuration? duration, int defaultUnitIndex = 1)
    {
        if (duration is null) return (null, defaultUnitIndex);
        var text = duration.Duration.IsInvalidNumber
            ? duration.Duration.Text
            : duration.Duration.Number?.ToString("G", CultureInfo.InvariantCulture) ?? duration.Duration.Text;
        var idx = StepParameters.DurationUnitChoices.Index()
            .FirstOrDefault(c => c.Item.Code == duration.Unit, (-1, null!)).Index;
        return (text, idx >= 0 ? idx : defaultUnitIndex);
    }

    public static (List<RecipeScheduleGroup> Groups, Dictionary<RecipeScheduleItem, ScheduleNodeEdit> Sources) BuildGroups(
        IReadOnlyList<ScheduleGroupItem> groups)
    {
        var sources = new Dictionary<RecipeScheduleItem, ScheduleNodeEdit>(ReferenceEqualityComparer.Instance);
        var built = new List<RecipeScheduleGroup>(groups.Count);
        foreach (var group in groups)
        {
            var (model, groupSources) = group.ToModel();
            built.Add(model);
            foreach (var (k, v) in groupSources) sources[k] = v;
        }
        return (built, sources);
    }

    public static string ApplyErrors(
        RecipeParameterAnalysis analysis,
        IReadOnlyList<ParameterPackItem> packs,
        ParameterPackItem? selectedPack,
        IReadOnlyList<StepParamCard> moduleCards,
        IReadOnlyList<ScheduleGroupItem> groups,
        Dictionary<RecipeScheduleItem, ScheduleNodeEdit> scheduleSources)
    {
        var allStages = groups.SelectMany(g => g.Tree.AllStages()).ToArray();
        var refs = allStages.Where(s => s.PackId is not null).GroupBy(s => s.PackId!.Value).ToDictionary(g => g.Key, g => g.Count());
        foreach (var pack in packs)
        {
            pack.SetStageRefCount(refs.GetValueOrDefault(pack.Id));
            var packErrors = analysis.Problems.Where(p => p.PackId == pack.Id && p.StepId is null).Select(p => p.Message.TrimEnd('。')).ToArray();
            var hasStepError = analysis.Problems.Any(p => p.PackId == pack.Id && p.StepId is not null);
            pack.SetError(packErrors.Length > 0 ? string.Join("；", packErrors) : hasStepError ? "存在无效步骤参数" : "");
        }

        if (selectedPack is not null)
        {
            var byStep = analysis.Problems.Where(p => p.PackId == selectedPack.Id && p.StepId is not null).ToLookup(p => p.StepId!.Value);
            foreach (var card in moduleCards)
                foreach (var param in card.Params)
                    param.SetError(string.Join("；", byStep[card.StepId].Where(p => p.ParamKey == param.Key).Select(p => p.Message.TrimEnd('。'))));
        }

        var byNode = analysis.Problems.Where(p => p.ScheduleItem is not null && scheduleSources.ContainsKey(p.ScheduleItem))
            .ToLookup(p => scheduleSources[p.ScheduleItem!], p => p.Message.TrimEnd('。'), ReferenceEqualityComparer.Instance);
        foreach (var group in groups)
        {
            var groupErrors = analysis.Problems.Where(p => p.GroupId == group.Id && p.ScheduleItem is null && !p.IsTotalDuration)
                .Select(p => p.Message.TrimEnd('。')).ToArray();
            var totalErr = string.Join("；", analysis.Problems.Where(p => p.GroupId == group.Id && p.IsTotalDuration)
                .Select(p => p.Message.TrimEnd('。')));
            group.SetTotalDurationError(totalErr);
            var hasChildErr = analysis.Problems.Any(p => p.GroupId == group.Id && (p.ScheduleItem is not null || p.IsTotalDuration));
            group.SetError(groupErrors.Length > 0 ? string.Join("；", groupErrors) : hasChildErr ? "组内存在待修正项" : "");
            foreach (var row in group.Tree.Rows) row.SetError(string.Join("；", byNode[row]));
        }

        return string.Join("；", analysis.Problems.Where(p => p.GroupId is null && p.IsTotalDuration).Select(p => p.Message.TrimEnd('。')));
    }

    public static void SyncAllGroups(
        IReadOnlyList<ScheduleGroupItem> groups,
        IReadOnlyList<ParameterPackItem> packs,
        TestFlow? flow)
    {
        var packMap = new Dictionary<Guid, ParameterPackItem>(packs.Count);
        foreach (var pack in packs)
        {
            if (pack.Id != Guid.Empty) packMap.TryAdd(pack.Id, pack);
        }
        var moduleSteps = flow?.Plan.ParameterSteps() ?? [];
        foreach (var group in groups)
        {
            var stages = group.Tree.AllStages();
            for (var i = 0; i < stages.Count; i++)
            {
                stages[i].SetIndex(i + 1);
                stages[i].SyncPacks(packs);
                UpdateStageSummary(stages[i], packMap, moduleSteps);
            }
        }
    }

    public static void UpdateGroupBadges(IReadOnlyList<ScheduleGroupItem> groups, RecipeTimeline timeline)
    {
        var firstByGroup = timeline.Groups.GroupBy(g => g.GroupId).ToDictionary(g => g.Key, g => g.First());
        foreach (var group in groups)
        {
            var badge = firstByGroup.TryGetValue(group.Id, out var info) && info.DurationSeconds > 0
                ? StepParameters.FormatDuration(info.DurationSeconds)
                : "";
            group.SetDurationBadge(badge);
        }
    }

    private static void UpdateStageSummary(
        TimingStageEdit stage,
        Dictionary<Guid, ParameterPackItem> packMap,
        IReadOnlyList<FlowParameterStep> moduleSteps)
    {
        var pack = stage.PackId is { } id && packMap.TryGetValue(id, out var found) ? found : null;
        var parts = new List<string>(4) { pack is not null && !string.IsNullOrWhiteSpace(pack.Name) ? pack.Name.Trim() : "未选参数包" };
        var model = stage.ToModel();
        if (StepParameters.TryConvertDurationSeconds(model.Duration, model.Unit, out var sec))
            parts.Add(stage.RepeatCount > 1 ? $"{StepParameters.FormatDuration(sec)} ×{stage.RepeatCount}" : StepParameters.FormatDuration(sec));
        if (pack is not null && moduleSteps.Count > 0)
        {
            var summaries = moduleSteps.Where(s => pack.ParamStore.TryGetValue(s.StepId, out var vals) && vals.Count > 0)
                .Select(s => StepParameters.FormatSummary(s.FunctionCode, false, pack.ParamStore[s.StepId]))
                .Where(text => text.Length > 0).ToArray();
            if (summaries.Length > 0) parts.Add(string.Join(" | ", summaries));
        }
        stage.SetSummary(string.Join(" · ", parts));
    }

    public static string NextUniqueName(IEnumerable<string> existing, string prefix)
    {
        var used = new HashSet<string>(existing.Select(name => name.Trim()), StringComparer.OrdinalIgnoreCase);
        for (var n = 1; ; n++) if (!used.Contains($"{prefix}{n}")) return $"{prefix}{n}";
    }

    public static string NextCopyName(IEnumerable<string> existing, string baseName)
    {
        var used = new HashSet<string>(existing.Select(name => name.Trim()), StringComparer.OrdinalIgnoreCase);
        var candidate = $"{baseName} 副本";
        if (!used.Contains(candidate)) return candidate;
        for (var n = 2; ; n++) if (!used.Contains($"{candidate} {n}")) return $"{candidate} {n}";
    }

    public static void RemoveOrphans(IReadOnlyList<Guid> orphanStepIds, IReadOnlyList<ParameterPackItem> packs)
    {
        foreach (var stepId in orphanStepIds)
            foreach (var pack in packs) { pack.ParamStore.Remove(stepId); pack.ExtraParams.Remove(stepId); }
    }

    public static void RefreshPreviewRow(IReadOnlyList<FlowPreviewRow> rows, StepParamCard card, ParameterPackItem? selectedPack)
    {
        if (selectedPack is null || rows.FirstOrDefault(item => item.StepId == card.StepId) is not { } row) return;
        row.SetSummary(FlowPreviewBuilder.FormatStepLine(
            new(' ', row.Depth * 2), card.StepTitle, card.FunctionCode, false, card.StepId, delay: null, selectedPack.ParamStore));
    }

    public static int FindFlowIndex(IReadOnlyList<TestFlow> flows, Guid? selectedFlowId)
    {
        if (selectedFlowId is null) return 0;
        for (var i = 0; i < flows.Count; i++) if (flows[i].Id == selectedFlowId.Value) return i + 1;
        return -1;
    }
}
