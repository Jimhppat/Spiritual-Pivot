using System.Globalization;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>参数包命名、步骤参数同步、时序树错误映射与摘要辅助方法。</summary>
internal static class RecipeScheduleOps
{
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

    public static string ApplyErrors(
        RecipeParameterAnalysis analysis,
        IReadOnlyList<ParameterPackItem> packs,
        ParameterPackItem? selectedPack,
        IReadOnlyList<StepParamCard> moduleCards,
        IReadOnlyList<StepParamCard> timingCards,
        Dictionary<RecipeScheduleItem, ScheduleNodeEdit> scheduleSources,
        IReadOnlyList<ScheduleNodeEdit> scheduleRows,
        IReadOnlyList<TimingStageEdit> allStages)
    {
        var refs = allStages.Where(s => s.PackId is not null).GroupBy(s => s.PackId!.Value).ToDictionary(g => g.Key, g => g.Count());
        foreach (var pack in packs)
        {
            pack.SetStageRefCount(refs.GetValueOrDefault(pack.Id));
            var packErrors = analysis.Problems.Where(p => p.PackId == pack.Id && p.StepId is null).Select(p => p.Message.TrimEnd('。')).ToArray();
            var hasStepError = analysis.Problems.Any(p => p.PackId == pack.Id && p.StepId is not null);
            pack.SetError(packErrors.Length > 0 ? string.Join("；", packErrors) : hasStepError ? "存在无效步骤参数" : "");
        }

        if (selectedPack is not null)
            MapCardErrors(analysis.Problems.Where(p => p.PackId == selectedPack.Id && p.StepId is not null), moduleCards);
        MapCardErrors(analysis.Problems.Where(p => p.PackId is null && p.ScheduleItem is null && !p.IsTotalDuration && p.StepId is not null), timingCards);

        var byNode = analysis.Problems.Where(p => p.ScheduleItem is not null && scheduleSources.ContainsKey(p.ScheduleItem))
            .ToLookup(p => scheduleSources[p.ScheduleItem!], p => p.Message.TrimEnd('。'), ReferenceEqualityComparer.Instance);
        foreach (var row in scheduleRows) row.SetError(string.Join("；", byNode[row]));

        return string.Join("；", analysis.Problems.Where(p => p.IsTotalDuration).Select(p => p.Message.TrimEnd('。')));
    }

    private static void MapCardErrors(IEnumerable<RecipeParamProblem> problems, IReadOnlyList<StepParamCard> cards)
    {
        var byStep = problems.ToLookup(p => p.StepId!.Value);
        foreach (var card in cards)
            foreach (var param in card.Params)
                param.SetError(string.Join("；", byStep[card.StepId].Where(p => p.ParamKey == param.Key).Select(p => p.Message.TrimEnd('。'))));
    }

    public static string NextPackName(IReadOnlyList<ParameterPackItem> packs, string prefix)
    {
        var used = new HashSet<string>(packs.Select(p => p.Name.Trim()), StringComparer.OrdinalIgnoreCase);
        for (var n = 1; ; n++) if (!used.Contains($"{prefix}{n}")) return $"{prefix}{n}";
    }

    public static string NextCopyName(IReadOnlyList<ParameterPackItem> packs, string baseName)
    {
        var used = new HashSet<string>(packs.Select(p => p.Name.Trim()), StringComparer.OrdinalIgnoreCase);
        var candidate = $"{baseName} 副本";
        if (!used.Contains(candidate)) return candidate;
        for (var n = 2; ; n++) if (!used.Contains($"{candidate} {n}")) return $"{candidate} {n}";
    }

    public static void UpdateStageSummaries(
        IReadOnlyList<TimingStageEdit> stages,
        IReadOnlyList<ParameterPackItem> packs,
        TestFlow? flow)
    {
        var packMap = packs.ToDictionary(p => p.Id);
        var moduleSteps = flow?.Plan.ModuleParameterSteps() ?? [];
        foreach (var stage in stages)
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
    }

    public static void RemoveOrphans(
        IReadOnlyList<Guid> orphanStepIds,
        IReadOnlyList<ParameterPackItem> packs,
        Dictionary<Guid, Dictionary<string, StepParamValue>> timingStore,
        Dictionary<Guid, Dictionary<string, StepParamValue>> extraTimings)
    {
        foreach (var stepId in orphanStepIds)
        {
            foreach (var pack in packs) { pack.ParamStore.Remove(stepId); pack.ExtraParams.Remove(stepId); }
            timingStore.Remove(stepId);
            extraTimings.Remove(stepId);
        }
    }

    public static void SyncStages(IReadOnlyList<TimingStageEdit> stages, IReadOnlyList<ParameterPackItem> packs)
    {
        for (var i = 0; i < stages.Count; i++) { stages[i].SetIndex(i + 1); stages[i].SyncPacks(packs); }
    }

    public static void RefreshPreviewRow(
        IReadOnlyList<FlowPreviewRow> rows,
        StepParamCard card,
        ParameterPackItem? selectedPack,
        IReadOnlyDictionary<Guid, Dictionary<string, StepParamValue>> timingStore)
    {
        if (selectedPack is null || rows.FirstOrDefault(item => item.StepId == card.StepId) is not { } row) return;
        row.SetSummary(FlowPreviewBuilder.FormatStepLine(
            new(' ', row.Depth * 2), card.StepTitle, card.FunctionCode, false, card.StepId, selectedPack.ParamStore, timingStore));
    }

    public static int FindFlowIndex(IReadOnlyList<TestFlow> flows, Guid? selectedFlowId)
    {
        if (selectedFlowId is null) return 0;
        for (var i = 0; i < flows.Count; i++) if (flows[i].Id == selectedFlowId.Value) return i + 1;
        return -1;
    }
}
