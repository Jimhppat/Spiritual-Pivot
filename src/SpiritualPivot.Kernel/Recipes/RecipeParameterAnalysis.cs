using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Kernel.Recipes;

/// <summary>配方模块参数包、流程步骤时长与时序阶段校验中的一处错误。</summary>
public sealed record RecipeParamProblem(
    Guid? PackId,
    Guid? StepId,
    string? ParamKey,
    int? StageIndex,
    string Message);

/// <summary>对照绑定测试流程校验模块参数包、步骤时长、孤立绑定与时序阶段。</summary>
public sealed class RecipeParameterAnalysis
{
    private RecipeParameterAnalysis(
        IReadOnlyList<RecipeParamProblem> problems,
        IReadOnlyList<Guid> orphanStepIds,
        bool isFlowMissing) =>
        (Problems, OrphanStepIds, IsFlowMissing) = (problems, orphanStepIds, isFlowMissing);

    public IReadOnlyList<RecipeParamProblem> Problems { get; }
    public IReadOnlyList<Guid> OrphanStepIds { get; }
    public bool IsFlowMissing { get; }

    public static RecipeParameterAnalysis Run(BurnInRecipe recipe, TestFlow? flow)
    {
        var problems = new List<RecipeParamProblem>();
        var orphans = new List<Guid>();
        var seenOrphans = new HashSet<Guid>();

        if (recipe.FlowId is null)
            return RunUnbound(recipe, problems, orphans, seenOrphans);

        if (flow is null)
        {
            problems.Add(new(null, null, null, null, "绑定的测试流程不存在或未能加载，请重新选择。"));
            return new(problems, orphans, isFlowMissing: true);
        }

        if (flow.Id != recipe.FlowId.Value)
        {
            problems.Add(new(null, null, null, null, "绑定的测试流程标识不匹配。"));
            return new(problems, orphans, isFlowMissing: false);
        }

        var moduleSteps = flow.Plan.ModuleParameterSteps();
        var timingSteps = flow.Plan.TimingSteps();
        var moduleIds = new HashSet<Guid>(moduleSteps.Select(step => step.StepId));
        var timingIds = new HashSet<Guid>(timingSteps.Select(step => step.StepId));

        var validPackIds = ValidatePacks(recipe.ParameterPacks, moduleSteps, moduleIds, timingIds, problems, orphans, seenOrphans);
        ValidateStepTimings(recipe.StepTimings, timingSteps, timingIds, moduleIds, problems, orphans, seenOrphans);
        ValidateStages(recipe.Stages, validPackIds, problems);
        return new(problems, orphans, isFlowMissing: false);
    }

    private static RecipeParameterAnalysis RunUnbound(
        BurnInRecipe recipe,
        List<RecipeParamProblem> problems,
        List<Guid> orphans,
        HashSet<Guid> seenOrphans)
    {
        var hasTimings = recipe.StepTimings.Any(e => e.Value.Count > 0);
        if (recipe.ParameterPacks.Count == 0 && recipe.Stages.Count == 0 && !hasTimings)
            return new(problems, orphans, isFlowMissing: false);

        foreach (var pack in recipe.ParameterPacks)
            foreach (var entry in pack.StepParams)
                if (entry.Value.Count > 0 && seenOrphans.Add(entry.Key)) orphans.Add(entry.Key);
        foreach (var entry in recipe.StepTimings)
            if (entry.Value.Count > 0 && seenOrphans.Add(entry.Key)) orphans.Add(entry.Key);

        problems.Add(new(null, null, null, null, "未绑定测试流程，无法保存参数包、步骤时长或时序。"));
        return new(problems, orphans, isFlowMissing: false);
    }

    private static HashSet<Guid> ValidatePacks(
        IReadOnlyList<RecipeParameterPack> packs,
        IReadOnlyList<FlowParameterStep> moduleSteps,
        HashSet<Guid> moduleIds,
        HashSet<Guid> timingIds,
        List<RecipeParamProblem> problems,
        List<Guid> orphans,
        HashSet<Guid> seenOrphans)
    {
        var validIds = new HashSet<Guid>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pack in packs)
        {
            if (pack.Id == Guid.Empty)
                problems.Add(new(pack.Id, null, null, null, "参数包标识不能为空。"));
            else if (!validIds.Add(pack.Id))
                problems.Add(new(pack.Id, null, null, null, "参数包标识重复。"));

            ValidatePackName(pack, seenNames, problems);
            ValidatePackSteps(pack, moduleSteps, moduleIds, timingIds, problems, orphans, seenOrphans);
        }

        return validIds;
    }

    private static void ValidatePackName(
        RecipeParameterPack pack,
        HashSet<string> seenNames,
        List<RecipeParamProblem> problems)
    {
        if (string.IsNullOrWhiteSpace(pack.Name))
        {
            problems.Add(new(pack.Id, null, null, null, "参数包名称不能为空。"));
            return;
        }
        var trimmed = pack.Name.Trim();
        if (trimmed.Length > RecipeParameterPack.MaxNameLength)
            problems.Add(new(pack.Id, null, null, null, $"参数包名称不能超过 {RecipeParameterPack.MaxNameLength} 个字符。"));
        else if (trimmed.Any(char.IsControl))
            problems.Add(new(pack.Id, null, null, null, "参数包名称不能包含换行或控制字符。"));
        else if (!seenNames.Add(trimmed))
            problems.Add(new(pack.Id, null, null, null, $"参数包名称“{trimmed}”重复。"));
    }

    private static void ValidatePackSteps(
        RecipeParameterPack pack,
        IReadOnlyList<FlowParameterStep> moduleSteps,
        HashSet<Guid> moduleIds,
        HashSet<Guid> timingIds,
        List<RecipeParamProblem> problems,
        List<Guid> orphans,
        HashSet<Guid> seenOrphans)
    {
        foreach (var step in moduleSteps)
        {
            if (!pack.StepParams.TryGetValue(step.StepId, out var values) || values.Count == 0) continue;
            if (FlowFunctions.Find(step.FunctionCode) is not { } function) continue;
            StepParameters.Validate(function, isEnd: false, values,
                (msg, key) => problems.Add(new(pack.Id, step.StepId, key, null, msg)));
        }

        foreach (var entry in pack.StepParams)
        {
            if (entry.Value.Count == 0 || moduleIds.Contains(entry.Key)) continue;
            if (seenOrphans.Add(entry.Key)) orphans.Add(entry.Key);
            var msg = timingIds.Contains(entry.Key)
                ? "时间步骤参数须在“时序编辑器”中配置，不能保存在模块参数包中。"
                : "流程步骤已变更，存在失效的参数配置，请清理或重新绑定。";
            problems.Add(new(pack.Id, entry.Key, null, null, msg));
        }
    }

    private static void ValidateStepTimings(
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> stepTimings,
        IReadOnlyList<FlowParameterStep> timingSteps,
        HashSet<Guid> timingIds,
        HashSet<Guid> moduleIds,
        List<RecipeParamProblem> problems,
        List<Guid> orphans,
        HashSet<Guid> seenOrphans)
    {
        foreach (var step in timingSteps)
        {
            if (!stepTimings.TryGetValue(step.StepId, out var values) || values.Count == 0) continue;
            StepParameters.Validate(FlowFunctions.Wait, isEnd: false, values,
                (msg, key) => problems.Add(new(null, step.StepId, key, null, msg)));
        }

        foreach (var entry in stepTimings)
        {
            if (entry.Value.Count == 0 || timingIds.Contains(entry.Key)) continue;
            if (seenOrphans.Add(entry.Key)) orphans.Add(entry.Key);
            var msg = moduleIds.Contains(entry.Key)
                ? "模块步骤参数须在“参数编辑器”中配置，不能保存在步骤时长中。"
                : "流程时间步骤已变更，存在失效的时长配置，请清理或重新绑定。";
            problems.Add(new(null, entry.Key, null, null, msg));
        }
    }

    private static void ValidateStages(
        IReadOnlyList<RecipeStage> stages,
        HashSet<Guid> validPackIds,
        List<RecipeParamProblem> problems)
    {
        var totalSeconds = 0d;
        var overflow = false;

        for (var i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            if (stage.PackId == Guid.Empty || !validPackIds.Contains(stage.PackId))
                problems.Add(new(null, null, null, i, "请选择有效的参数包。"));

            var numOk = stage.Duration is { IsNumber: true, IsInvalidNumber: false, Number: { } num }
                && double.IsFinite(num) && num > 0;
            if (!numOk)
                problems.Add(new(null, null, null, i, "运行时长须为大于 0 的数值。"));

            var unitOk = StepParameters.IsValidDurationUnit(stage.Unit);
            if (!unitOk)
                problems.Add(new(null, null, null, i, $"不支持的时间单位“{stage.Unit}”。"));

            if (!numOk || !unitOk) continue;
            if (!StepParameters.TryConvertDurationSeconds(stage.Duration, stage.Unit, out var sec))
            {
                problems.Add(new(null, null, null, i, "运行时长换算后超出可计算范围。"));
                continue;
            }
            totalSeconds += sec;
            if (!double.IsFinite(totalSeconds)) overflow = true;
        }

        if (overflow)
            problems.Add(new(null, null, null, null, "总运行时长超出可计算范围。"));
    }
}
