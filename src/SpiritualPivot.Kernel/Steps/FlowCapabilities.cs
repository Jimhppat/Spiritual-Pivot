using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Recipes;

namespace SpiritualPivot.Kernel.Steps;

/// <summary>流程功能映射到通道功能与所需工作模式的能力需求。</summary>
public sealed record FlowFunctionCapability(
    string FunctionCode,
    string Category,
    ChannelFunction ChannelFunction,
    IReadOnlyList<FunctionMode> RequiredModes);

/// <summary>流程功能、配方模式与硬件通道能力的静态桥接表。</summary>
public static class FlowCapabilities
{
    private static readonly IReadOnlyList<FunctionMode> PowerModes = [FunctionMode.VoltageSource];

    /// <summary>将流程功能码映射为对应的硬件通道功能。</summary>
    public static ChannelFunction? ChannelFunctionOf(string? functionCode) => functionCode switch
    {
        var code when string.Equals(code, FlowFunctions.Power.Code, StringComparison.Ordinal) => ChannelFunction.DcSupply,
        var code when string.Equals(code, FlowFunctions.Load.Code, StringComparison.Ordinal) => ChannelFunction.Load,
        _ => null
    };

    /// <summary>将配方电子负载模式码映射为内核工作模式枚举。</summary>
    public static FunctionMode? LoadModeOf(string? modeCode) => modeCode switch
    {
        "CC" => FunctionMode.LoadConstantCurrent,
        "CV" => FunctionMode.LoadConstantVoltage,
        "CP" => FunctionMode.LoadConstantPower,
        "CR" => FunctionMode.LoadConstantResistance,
        "LED" => FunctionMode.LoadLed,
        _ => null
    };

    /// <summary>从测试流程及配方排程引用的参数包中提取能力需求。</summary>
    public static IReadOnlyList<FlowFunctionCapability> ExtractDemands(StepPlan plan, BurnInRecipe? recipe = null)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var paramSteps = plan.ParameterSteps();
        if (paramSteps.Count == 0) return [];

        var stepIdsByFunction = new Dictionary<string, List<Guid>>(StringComparer.Ordinal);
        foreach (var step in paramSteps)
        {
            if (ChannelFunctionOf(step.FunctionCode) is null) continue;
            if (!stepIdsByFunction.TryGetValue(step.FunctionCode, out var list))
            {
                list = [];
                stepIdsByFunction[step.FunctionCode] = list;
            }
            list.Add(step.StepId);
        }
        if (stepIdsByFunction.Count == 0) return [];

        var activePacks = CollectReferencedPacks(recipe);
        var demands = new List<FlowFunctionCapability>();
        foreach (var fn in FlowFunctions.All)
        {
            if (ChannelFunctionOf(fn.Code) is not { } channelFn) continue;
            if (!stepIdsByFunction.TryGetValue(fn.Code, out var stepIds)) continue;
            var modes = ResolveModes(fn.Code, stepIds, activePacks);
            demands.Add(new(fn.Code, fn.Category, channelFn, modes));
        }
        return Array.AsReadOnly(demands.ToArray());
    }

    private static IReadOnlyList<FunctionMode> ResolveModes(
        string functionCode, IReadOnlyList<Guid> stepIds, IReadOnlyList<RecipeParameterPack> activePacks)
    {
        if (string.Equals(functionCode, FlowFunctions.Power.Code, StringComparison.Ordinal))
            return PowerModes;
        if (!string.Equals(functionCode, FlowFunctions.Load.Code, StringComparison.Ordinal) || activePacks.Count == 0)
            return [];

        var modes = new HashSet<FunctionMode>();
        foreach (var pack in activePacks)
        {
            foreach (var stepId in stepIds)
            {
                if (!pack.StepParams.TryGetValue(stepId, out var values)) continue;
                if (!values.TryGetValue(StepParameters.LoadModeKey, out var value) || value.IsNumber) continue;
                if (LoadModeOf(value.Text) is { } mode) modes.Add(mode);
            }
        }
        return modes.Count == 0 ? [] : Array.AsReadOnly(modes.OrderBy(m => m).ToArray());
    }

    private static IReadOnlyList<RecipeParameterPack> CollectReferencedPacks(BurnInRecipe? recipe)
    {
        if (recipe is null || recipe.ParameterPacks.Count == 0 || recipe.ScheduleGroups.Count == 0) return [];
        var usedIds = new HashSet<Guid>();
        foreach (var group in recipe.ScheduleGroups)
            CollectPackIds(group.Items, usedIds, 0);
        if (usedIds.Count == 0) return [];
        return [.. recipe.ParameterPacks.Where(pack => usedIds.Contains(pack.Id))];
    }

    private static void CollectPackIds(IReadOnlyList<RecipeScheduleItem> items, HashSet<Guid> usedIds, int depth)
    {
        if (depth > StepPlanAnalysis.MaxDepth) return;
        foreach (var item in items)
        {
            if (item is RecipeStage stage) usedIds.Add(stage.PackId);
            else if (item is RecipeStageLoop loop) CollectPackIds(loop.Items, usedIds, depth + 1);
        }
    }
}
