using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Kernel.Recipes;

/// <summary>配方模块参数包、串行时序组、阶段树与总时长校验中的一处错误。</summary>
public sealed record RecipeParamProblem(
    Guid? PackId,
    Guid? GroupId,
    Guid? StepId,
    string? ParamKey,
    RecipeScheduleItem? ScheduleItem,
    bool IsTotalDuration,
    string Message);

/// <summary>对照绑定测试流程校验模块参数包、串行时序组与总测试时长。</summary>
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
            problems.Add(new(null, null, null, null, null, false, "绑定的测试流程不存在或未能加载，请重新选择。"));
            return new(problems, orphans, isFlowMissing: true);
        }

        if (flow.Id != recipe.FlowId.Value)
        {
            problems.Add(new(null, null, null, null, null, false, "绑定的测试流程标识不匹配。"));
            return new(problems, orphans, isFlowMissing: false);
        }

        var moduleSteps = flow.Plan.ParameterSteps();
        var moduleIds = new HashSet<Guid>(moduleSteps.Select(step => step.StepId));
        var timingIds = CollectTimingStepIds(flow.Plan.Items);

        var validPackIds = ValidatePacks(recipe.ParameterPacks, moduleSteps, moduleIds, timingIds, problems, orphans, seenOrphans);
        var (hasAnyStage, recipeCycleSec, recipeOverflow) = ValidateGroups(recipe.ScheduleGroups, validPackIds, problems);
        ValidateDuration(recipe.TotalDuration, groupId: null, hasAnyStage, recipeCycleSec, recipeOverflow, "总测试时长", problems);
        return new(problems, orphans, isFlowMissing: false);
    }

    private static HashSet<Guid> CollectTimingStepIds(IReadOnlyList<PlanItem> items)
    {
        var ids = new HashSet<Guid>();
        Walk(items);
        return ids;

        void Walk(IReadOnlyList<PlanItem> list)
        {
            foreach (var item in list)
            {
                if (item is PlanLoop loop) Walk(loop.Items);
                else if (item is PlanStep step && FlowFunctions.IsTiming(step.FunctionCode)) ids.Add(step.StepId);
            }
        }
    }

    private static RecipeParameterAnalysis RunUnbound(
        BurnInRecipe recipe,
        List<RecipeParamProblem> problems,
        List<Guid> orphans,
        HashSet<Guid> seenOrphans)
    {
        if (recipe.ParameterPacks.Count == 0 && recipe.ScheduleGroups.Count == 0 && recipe.TotalDuration is null)
            return new(problems, orphans, isFlowMissing: false);

        foreach (var pack in recipe.ParameterPacks)
            foreach (var entry in pack.StepParams)
                if (entry.Value.Count > 0 && seenOrphans.Add(entry.Key)) orphans.Add(entry.Key);

        problems.Add(new(null, null, null, null, null, false, "未绑定测试流程，无法保存参数包或时序组。"));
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
            if (pack.Id == Guid.Empty) problems.Add(new(pack.Id, null, null, null, null, false, "参数包标识不能为空。"));
            else if (!validIds.Add(pack.Id)) problems.Add(new(pack.Id, null, null, null, null, false, "参数包标识重复。"));
            ValidateUniqueName(pack.Name, RecipeParameterPack.MaxNameLength, "参数包名称", seenNames,
                msg => problems.Add(new(pack.Id, null, null, null, null, false, msg)));
            ValidatePackSteps(pack, moduleSteps, moduleIds, timingIds, problems, orphans, seenOrphans);
        }
        return validIds;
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
                (msg, key) => problems.Add(new(pack.Id, null, step.StepId, key, null, false, msg)));
        }

        foreach (var entry in pack.StepParams)
        {
            if (entry.Value.Count == 0 || moduleIds.Contains(entry.Key)) continue;
            if (seenOrphans.Add(entry.Key)) orphans.Add(entry.Key);
            var msg = timingIds.Contains(entry.Key)
                ? "流程步骤延时由测试流程定义，不能保存在模块参数包中。"
                : "流程步骤已变更，存在失效的参数配置，请清理或重新绑定。";
            problems.Add(new(pack.Id, null, entry.Key, null, null, false, msg));
        }
    }

    private static (bool HasAnyStage, double RecipeCycleSec, bool Overflow) ValidateGroups(
        IReadOnlyList<RecipeScheduleGroup> groups,
        HashSet<Guid> validPackIds,
        List<RecipeParamProblem> problems)
    {
        var seenIds = new HashSet<Guid>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasAnyStage = false;
        var recipeCycle = 0d;
        var recipeOverflow = false;

        foreach (var group in groups)
        {
            if (group.Id == Guid.Empty) problems.Add(new(null, group.Id, null, null, null, false, "时序组标识不能为空。"));
            else if (!seenIds.Add(group.Id)) problems.Add(new(null, group.Id, null, null, null, false, "时序组标识重复。"));
            ValidateUniqueName(group.Name, RecipeScheduleGroup.MaxNameLength, "时序组名称", seenNames,
                msg => problems.Add(new(null, group.Id, null, null, null, false, msg)));

            if (group.Items.Count == 0) problems.Add(new(null, group.Id, null, null, null, false, "时序组中至少需要一个时序阶段。"));
            var groupHasStage = false;
            var groupOverflow = false;
            var groupCycle = WalkSchedule(group.Items, 0, group.Id, validPackIds, problems, ref groupHasStage, ref groupOverflow);
            if (groupOverflow) problems.Add(new(null, group.Id, null, null, null, false, "时序组单轮时长超出可计算范围。"));

            var groupTarget = ValidateDuration(group.TotalDuration, group.Id, groupHasStage, groupCycle, groupOverflow, "组总时长", problems);
            if (groupHasStage) hasAnyStage = true;

            var effective = groupTarget ?? (groupOverflow ? 0 : groupCycle);
            if (groupTarget is null && groupOverflow) recipeOverflow = true;
            else if (!double.IsFinite(recipeCycle + effective)) { recipeOverflow = true; recipeCycle = 0; }
            else recipeCycle += effective;
        }

        if (recipeOverflow) problems.Add(new(null, null, null, null, null, false, "单轮总时长超出可计算范围。"));
        return (hasAnyStage, recipeCycle, recipeOverflow);
    }

    private static double WalkSchedule(
        IReadOnlyList<RecipeScheduleItem> items,
        int depth,
        Guid groupId,
        HashSet<Guid> validPackIds,
        List<RecipeParamProblem> problems,
        ref bool hasAnyStage,
        ref bool overflow)
    {
        var sum = 0d;
        foreach (var item in items)
        {
            var delta = item is RecipeStageLoop loop
                ? ValidateLoop(loop, depth, groupId, validPackIds, problems, ref hasAnyStage, ref overflow)
                : ValidateStage((RecipeStage)item, groupId, validPackIds, problems, ref hasAnyStage, ref overflow);
            var next = sum + delta;
            if (!double.IsFinite(delta) || !double.IsFinite(next)) { overflow = true; sum = 0; }
            else sum = next;
        }
        return sum;
    }

    private static double ValidateLoop(
        RecipeStageLoop loop,
        int depth,
        Guid groupId,
        HashSet<Guid> validPackIds,
        List<RecipeParamProblem> problems,
        ref bool hasAnyStage,
        ref bool overflow)
    {
        if (loop.Count < 1) problems.Add(new(null, groupId, null, null, loop, false, "循环次数应为正整数。"));
        if (loop.Items.Count == 0) problems.Add(new(null, groupId, null, null, loop, false, "循环中没有时序阶段。"));
        if (depth >= StepPlanAnalysis.MaxDepth)
        {
            problems.Add(new(null, groupId, null, null, loop, false, $"时序循环嵌套超过 {StepPlanAnalysis.MaxDepth} 层。"));
            return 0;
        }
        var body = WalkSchedule(loop.Items, depth + 1, groupId, validPackIds, problems, ref hasAnyStage, ref overflow);
        var repeated = body * Math.Max(0, loop.Count);
        if (!double.IsFinite(repeated)) { overflow = true; return 0; }
        return repeated;
    }

    private static double ValidateStage(
        RecipeStage stage,
        Guid groupId,
        HashSet<Guid> validPackIds,
        List<RecipeParamProblem> problems,
        ref bool hasAnyStage,
        ref bool overflow)
    {
        hasAnyStage = true;
        if (stage.PackId == Guid.Empty || !validPackIds.Contains(stage.PackId))
            problems.Add(new(null, groupId, null, null, stage, false, "请选择有效的参数包。"));

        var numOk = stage.Duration is { IsNumber: true, IsInvalidNumber: false, Number: { } num } && double.IsFinite(num) && num > 0;
        if (!numOk) problems.Add(new(null, groupId, null, null, stage, false, "运行时长须为大于 0 的数值。"));

        var unitOk = StepParameters.IsValidDurationUnit(stage.Unit);
        if (!unitOk) problems.Add(new(null, groupId, null, null, stage, false, $"不支持的时间单位“{stage.Unit}”。"));

        if (stage.RepeatCount < 1) problems.Add(new(null, groupId, null, null, stage, false, "循环次数应为正整数。"));
        if (!numOk || !unitOk || stage.RepeatCount < 1) return 0;

        if (!StepParameters.TryConvertDurationSeconds(stage.Duration, stage.Unit, out var unitSec))
        {
            problems.Add(new(null, groupId, null, null, stage, false, "运行时长换算后超出可计算范围。"));
            return 0;
        }
        var total = unitSec * stage.RepeatCount;
        if (!double.IsFinite(total)) { overflow = true; return 0; }
        return total;
    }

    private static double? ValidateDuration(
        RecipeDuration? duration,
        Guid? groupId,
        bool hasAnyStage,
        double cycleSeconds,
        bool cycleOverflow,
        string label,
        List<RecipeParamProblem> problems)
    {
        if (duration is null) return null;
        var numOk = duration.Duration is { IsNumber: true, IsInvalidNumber: false, Number: { } num } && double.IsFinite(num) && num > 0;
        if (!numOk) problems.Add(new(null, groupId, null, null, null, true, $"{label}须为大于 0 的数值。"));

        var unitOk = StepParameters.IsValidDurationUnit(duration.Unit);
        if (!unitOk) problems.Add(new(null, groupId, null, null, null, true, $"不支持的时间单位“{duration.Unit}”。"));

        double? validSeconds = null;
        if (numOk && unitOk)
        {
            if (StepParameters.TryConvertDurationSeconds(duration.Duration, duration.Unit, out var sec)) validSeconds = sec;
            else problems.Add(new(null, groupId, null, null, null, true, $"{label}换算后超出可计算范围。"));
        }

        if (!hasAnyStage || (!cycleOverflow && cycleSeconds <= 0))
            problems.Add(new(null, groupId, null, null, null, true, $"设置{label}前须至少配置一个有效时序阶段。"));
        return validSeconds;
    }

    private static void ValidateUniqueName(string? raw, int maxLen, string label, HashSet<string> seen, Action<string> report)
    {
        if (string.IsNullOrWhiteSpace(raw)) { report($"{label}不能为空。"); return; }
        var trimmed = raw.Trim();
        if (trimmed.Length > maxLen) report($"{label}不能超过 {maxLen} 个字符。");
        else if (trimmed.Any(char.IsControl)) report($"{label}不能包含换行或控制字符。");
        else if (!seen.Add(trimmed)) report($"{label}“{trimmed}”重复。");
    }
}
