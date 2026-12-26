using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Kernel.Recipes;

/// <summary>配方模块参数包、流程步骤时长、时序树与外部总时长校验中的一处错误。</summary>
public sealed record RecipeParamProblem(
    Guid? PackId,
    Guid? StepId,
    string? ParamKey,
    RecipeScheduleItem? ScheduleItem,
    bool IsTotalDuration,
    string Message);

/// <summary>对照绑定测试流程校验模块参数包、步骤时长、时序树与总测试时长。</summary>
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
            problems.Add(new(null, null, null, null, false, "绑定的测试流程不存在或未能加载，请重新选择。"));
            return new(problems, orphans, isFlowMissing: true);
        }

        if (flow.Id != recipe.FlowId.Value)
        {
            problems.Add(new(null, null, null, null, false, "绑定的测试流程标识不匹配。"));
            return new(problems, orphans, isFlowMissing: false);
        }

        var moduleSteps = flow.Plan.ModuleParameterSteps();
        var timingSteps = flow.Plan.TimingSteps();
        var moduleIds = new HashSet<Guid>(moduleSteps.Select(step => step.StepId));
        var timingIds = new HashSet<Guid>(timingSteps.Select(step => step.StepId));

        var validPackIds = ValidatePacks(recipe.ParameterPacks, moduleSteps, moduleIds, timingIds, problems, orphans, seenOrphans);
        ValidateStepTimings(recipe.StepTimings, timingSteps, timingIds, moduleIds, problems, orphans, seenOrphans);
        var (hasAnyStage, cycleSeconds, cycleOverflow) = ValidateSchedule(recipe.Stages, validPackIds, problems);
        ValidateTotalDuration(recipe.TotalDuration, hasAnyStage, cycleSeconds, cycleOverflow, problems);
        return new(problems, orphans, isFlowMissing: false);
    }

    private static RecipeParameterAnalysis RunUnbound(
        BurnInRecipe recipe,
        List<RecipeParamProblem> problems,
        List<Guid> orphans,
        HashSet<Guid> seenOrphans)
    {
        var hasTimings = recipe.StepTimings.Any(e => e.Value.Count > 0);
        if (recipe.ParameterPacks.Count == 0 && recipe.Stages.Count == 0 && !hasTimings && recipe.TotalDuration is null)
            return new(problems, orphans, isFlowMissing: false);

        foreach (var pack in recipe.ParameterPacks)
            foreach (var entry in pack.StepParams)
                if (entry.Value.Count > 0 && seenOrphans.Add(entry.Key)) orphans.Add(entry.Key);
        foreach (var entry in recipe.StepTimings)
            if (entry.Value.Count > 0 && seenOrphans.Add(entry.Key)) orphans.Add(entry.Key);

        problems.Add(new(null, null, null, null, false, "未绑定测试流程，无法保存参数包、步骤时长或时序。"));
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
            if (pack.Id == Guid.Empty) problems.Add(new(pack.Id, null, null, null, false, "参数包标识不能为空。"));
            else if (!validIds.Add(pack.Id)) problems.Add(new(pack.Id, null, null, null, false, "参数包标识重复。"));
            ValidatePackName(pack, seenNames, problems);
            ValidatePackSteps(pack, moduleSteps, moduleIds, timingIds, problems, orphans, seenOrphans);
        }
        return validIds;
    }

    private static void ValidatePackName(RecipeParameterPack pack, HashSet<string> seenNames, List<RecipeParamProblem> problems)
    {
        if (string.IsNullOrWhiteSpace(pack.Name))
        {
            problems.Add(new(pack.Id, null, null, null, false, "参数包名称不能为空。"));
            return;
        }
        var trimmed = pack.Name.Trim();
        if (trimmed.Length > RecipeParameterPack.MaxNameLength)
            problems.Add(new(pack.Id, null, null, null, false, $"参数包名称不能超过 {RecipeParameterPack.MaxNameLength} 个字符。"));
        else if (trimmed.Any(char.IsControl))
            problems.Add(new(pack.Id, null, null, null, false, "参数包名称不能包含换行或控制字符。"));
        else if (!seenNames.Add(trimmed))
            problems.Add(new(pack.Id, null, null, null, false, $"参数包名称“{trimmed}”重复。"));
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
                (msg, key) => problems.Add(new(pack.Id, step.StepId, key, null, false, msg)));
        }

        foreach (var entry in pack.StepParams)
        {
            if (entry.Value.Count == 0 || moduleIds.Contains(entry.Key)) continue;
            if (seenOrphans.Add(entry.Key)) orphans.Add(entry.Key);
            var msg = timingIds.Contains(entry.Key)
                ? "时间步骤参数须在“时序编辑器”中配置，不能保存在模块参数包中。"
                : "流程步骤已变更，存在失效的参数配置，请清理或重新绑定。";
            problems.Add(new(pack.Id, entry.Key, null, null, false, msg));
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
                (msg, key) => problems.Add(new(null, step.StepId, key, null, false, msg)));
        }

        foreach (var entry in stepTimings)
        {
            if (entry.Value.Count == 0 || timingIds.Contains(entry.Key)) continue;
            if (seenOrphans.Add(entry.Key)) orphans.Add(entry.Key);
            var msg = moduleIds.Contains(entry.Key)
                ? "模块步骤参数须在“参数编辑器”中配置，不能保存在步骤时长中。"
                : "流程时间步骤已变更，存在失效的时长配置，请清理或重新绑定。";
            problems.Add(new(null, entry.Key, null, null, false, msg));
        }
    }

    private static (bool HasAnyStage, double CycleSeconds, bool Overflow) ValidateSchedule(
        IReadOnlyList<RecipeScheduleItem> items,
        HashSet<Guid> validPackIds,
        List<RecipeParamProblem> problems)
    {
        var hasAnyStage = false;
        var overflow = false;
        var cycleSeconds = WalkSchedule(items, 0, validPackIds, problems, ref hasAnyStage, ref overflow);
        if (overflow) problems.Add(new(null, null, null, null, false, "单轮总时长超出可计算范围。"));
        return (hasAnyStage, cycleSeconds, overflow);
    }

    private static double WalkSchedule(
        IReadOnlyList<RecipeScheduleItem> items,
        int depth,
        HashSet<Guid> validPackIds,
        List<RecipeParamProblem> problems,
        ref bool hasAnyStage,
        ref bool overflow)
    {
        var sum = 0d;
        foreach (var item in items)
        {
            var delta = item is RecipeStageLoop loop
                ? ValidateLoop(loop, depth, validPackIds, problems, ref hasAnyStage, ref overflow)
                : ValidateStage((RecipeStage)item, validPackIds, problems, ref hasAnyStage, ref overflow);
            var next = sum + delta;
            if (!double.IsFinite(delta) || !double.IsFinite(next)) { overflow = true; sum = 0; }
            else sum = next;
        }
        return sum;
    }

    private static double ValidateLoop(
        RecipeStageLoop loop,
        int depth,
        HashSet<Guid> validPackIds,
        List<RecipeParamProblem> problems,
        ref bool hasAnyStage,
        ref bool overflow)
    {
        if (loop.Count < 1) problems.Add(new(null, null, null, loop, false, "循环次数应为正整数。"));
        if (loop.Items.Count == 0) problems.Add(new(null, null, null, loop, false, "循环中没有时序阶段。"));
        if (depth >= StepPlanAnalysis.MaxDepth)
        {
            problems.Add(new(null, null, null, loop, false, $"时序循环嵌套超过 {StepPlanAnalysis.MaxDepth} 层。"));
            return 0;
        }
        var body = WalkSchedule(loop.Items, depth + 1, validPackIds, problems, ref hasAnyStage, ref overflow);
        var repeated = body * Math.Max(0, loop.Count);
        if (!double.IsFinite(repeated)) { overflow = true; return 0; }
        return repeated;
    }

    private static double ValidateStage(
        RecipeStage stage,
        HashSet<Guid> validPackIds,
        List<RecipeParamProblem> problems,
        ref bool hasAnyStage,
        ref bool overflow)
    {
        hasAnyStage = true;
        if (stage.PackId == Guid.Empty || !validPackIds.Contains(stage.PackId))
            problems.Add(new(null, null, null, stage, false, "请选择有效的参数包。"));

        var numOk = stage.Duration is { IsNumber: true, IsInvalidNumber: false, Number: { } num } && double.IsFinite(num) && num > 0;
        if (!numOk) problems.Add(new(null, null, null, stage, false, "运行时长须为大于 0 的数值。"));

        var unitOk = StepParameters.IsValidDurationUnit(stage.Unit);
        if (!unitOk) problems.Add(new(null, null, null, stage, false, $"不支持的时间单位“{stage.Unit}”。"));

        if (stage.RepeatCount < 1) problems.Add(new(null, null, null, stage, false, "循环次数应为正整数。"));
        if (!numOk || !unitOk || stage.RepeatCount < 1) return 0;

        if (!StepParameters.TryConvertDurationSeconds(stage.Duration, stage.Unit, out var unitSec))
        {
            problems.Add(new(null, null, null, stage, false, "运行时长换算后超出可计算范围。"));
            return 0;
        }
        var total = unitSec * stage.RepeatCount;
        if (!double.IsFinite(total)) { overflow = true; return 0; }
        return total;
    }

    private static void ValidateTotalDuration(
        RecipeDuration? totalDuration,
        bool hasAnyStage,
        double cycleSeconds,
        bool cycleOverflow,
        List<RecipeParamProblem> problems)
    {
        if (totalDuration is null) return;
        var numOk = totalDuration.Duration is { IsNumber: true, IsInvalidNumber: false, Number: { } num } && double.IsFinite(num) && num > 0;
        if (!numOk) problems.Add(new(null, null, null, null, true, "总测试时长须为大于 0 的数值。"));

        var unitOk = StepParameters.IsValidDurationUnit(totalDuration.Unit);
        if (!unitOk) problems.Add(new(null, null, null, null, true, $"不支持的时间单位“{totalDuration.Unit}”。"));

        if (numOk && unitOk && !StepParameters.TryConvertDurationSeconds(totalDuration.Duration, totalDuration.Unit, out _))
            problems.Add(new(null, null, null, null, true, "总测试时长换算后超出可计算范围。"));

        if (!hasAnyStage || (!cycleOverflow && cycleSeconds <= 0))
            problems.Add(new(null, null, null, null, true, "设置总测试时长前须至少配置一个有效时序阶段。"));
    }
}
