using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Application.Devices;

/// <summary>控制组按类型解析出的单组 PLC 接触器命令集合。</summary>
public sealed record GroupContactorBinding(string ContactorCode, string Label, IReadOnlyList<ControlCommand> Commands);

/// <summary>控制组绑定测试配方后的就绪评估与 PLC 接触器解析结果。</summary>
public sealed class GroupRecipePlan
{
    internal GroupRecipePlan(
        ControlPlan controlPlan,
        BurnInRecipe recipe,
        TestFlow? flow,
        bool usesPlc,
        bool usesPower,
        bool usesLoad,
        IReadOnlyList<GroupContactorBinding> contactorBindings,
        IReadOnlyList<ControlCommand> plcContactors,
        IReadOnlyList<GroupFunctionHardware> functionHardware,
        int powerChannelCount,
        int loadChannelCount,
        double totalDurationSeconds,
        bool isDurationOverflow,
        IReadOnlyList<string> issues)
    {
        ControlPlan = controlPlan;
        Recipe = recipe;
        Flow = flow;
        UsesPlc = usesPlc;
        UsesPower = usesPower;
        UsesLoad = usesLoad;
        ContactorBindings = contactorBindings;
        PlcContactors = plcContactors;
        FunctionHardware = functionHardware;
        PowerChannelCount = powerChannelCount;
        LoadChannelCount = loadChannelCount;
        TotalDurationSeconds = totalDurationSeconds;
        IsDurationOverflow = isDurationOverflow;
        Issues = issues;
    }

    public ControlPlan ControlPlan { get; }
    public BurnInRecipe Recipe { get; }
    public TestFlow? Flow { get; }
    public bool UsesPlc { get; }
    public bool UsesPower { get; }
    public bool UsesLoad { get; }
    public IReadOnlyList<GroupContactorBinding> ContactorBindings { get; }
    public IReadOnlyList<ControlCommand> PlcContactors { get; }
    public IReadOnlyList<GroupFunctionHardware> FunctionHardware { get; }
    public int PowerChannelCount { get; }
    public int LoadChannelCount { get; }
    public double TotalDurationSeconds { get; }
    public bool IsDurationOverflow { get; }
    public IReadOnlyList<string> Issues { get; }
    public string? BlockingReason => Issues.Count > 0 ? Issues[0] : null;
    public bool IsReady => Issues.Count == 0;
}

/// <summary>将控制组范围与测试配方绑定并按类型解析接触器。</summary>
public static class GroupRecipePlanner
{
    public static GroupRecipePlan Resolve(
        ControlPlan controlPlan,
        BurnInRecipe recipe,
        TestFlow? flow,
        IReadOnlyList<ChannelTwin>? projectChannels = null) =>
        ResolveCore(controlPlan, recipe, flow, projectChannels, hardware: null);

    public static GroupRecipePlan Resolve(
        ControlPlan controlPlan,
        BurnInRecipe recipe,
        TestFlow? flow,
        HardwareRouteContext hardware)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        return ResolveCore(controlPlan, recipe, flow, hardware.Channels, hardware);
    }

    private static GroupRecipePlan ResolveCore(
        ControlPlan controlPlan,
        BurnInRecipe recipe,
        TestFlow? flow,
        IReadOnlyList<ChannelTwin>? projectChannels,
        HardwareRouteContext? hardware)
    {
        ArgumentNullException.ThrowIfNull(controlPlan);
        ArgumentNullException.ThrowIfNull(recipe);

        var issues = new List<string>();
        if (controlPlan.Conflict is not null) issues.Add(controlPlan.Conflict);

        var (powerCount, loadCount) = CountChannelRoles(controlPlan.Channels, projectChannels);
        if (!TryValidateFlowBinding(recipe, flow, issues))
        {
            return new(controlPlan, recipe, flow, false, false, false, [], [], [], powerCount, loadCount, 0, false,
                Array.AsReadOnly(issues.ToArray()));
        }

        var validFlow = flow!;
        ValidateFlowAndRecipe(controlPlan, recipe, validFlow, hardware, issues,
            out var usesPlc, out var usesPower, out var usesLoad, out var bindings, out var functionHardware);
        var timeline = RecipeTimeline.Build(validFlow, recipe.ParameterPacks, recipe.ScheduleGroups, recipe.TotalDuration);

        // 任一阻断问题存在时统一清空输出，避免下游消费半成品计划。
        var isReady = issues.Count == 0;
        var finalBindings = isReady ? bindings : [];
        var flatContactors = isReady ? Array.AsReadOnly(bindings.SelectMany(b => b.Commands).ToArray()) : [];
        var finalHardware = isReady ? functionHardware : [];

        return new(controlPlan, recipe, validFlow, usesPlc, usesPower, usesLoad, finalBindings, flatContactors, finalHardware,
            powerCount, loadCount, timeline.TotalDurationSeconds, timeline.IsOverflow, Array.AsReadOnly(issues.ToArray()));
    }

    private static bool TryValidateFlowBinding(BurnInRecipe recipe, TestFlow? flow, List<string> issues)
    {
        if (recipe.FlowId is null)
        {
            issues.Add("所选配方未绑定测试流程。");
            return false;
        }
        if (flow is null)
        {
            issues.Add("所选配方绑定的测试流程缺失或未能加载。");
            return false;
        }
        if (flow.Id != recipe.FlowId.Value)
        {
            issues.Add("传入的测试流程与配方绑定标识不一致。");
            return false;
        }
        return true;
    }

    private static void ValidateFlowAndRecipe(
        ControlPlan controlPlan,
        BurnInRecipe recipe,
        TestFlow flow,
        HardwareRouteContext? hardware,
        List<string> issues,
        out bool usesPlc,
        out bool usesPower,
        out bool usesLoad,
        out IReadOnlyList<GroupContactorBinding> bindings,
        out IReadOnlyList<GroupFunctionHardware> functionHardware)
    {
        if (flow.Plan.Items.Count == 0) issues.Add("所选配方绑定的测试流程为空。");

        var stepAnalysis = StepPlanAnalysis.Run(flow.Plan);
        if (stepAnalysis.Problems.Count > 0)
            issues.Add($"测试流程存在未修正项：{stepAnalysis.Problems[0].Message}");

        var recipeAnalysis = RecipeParameterAnalysis.Run(recipe, flow);
        if (recipeAnalysis.Problems.Count > 0)
            issues.Add($"测试配方存在未修正项：{recipeAnalysis.Problems[0].Message}");

        var requiredTypes = flow.Plan.UsedPlcContactors();
        usesPlc = requiredTypes.Count > 0;
        usesPower = flow.Plan.Uses(FlowFunctions.Power.Code);
        usesLoad = flow.Plan.Uses(FlowFunctions.Load.Code);
        bindings = ResolveContactorBindings(controlPlan, requiredTypes, issues);

        if ((usesPower || usesLoad) && controlPlan.Channels.Count == 0)
            issues.Add("配方包含电源或负载步骤，但当前控制组没有逻辑通道。");

        functionHardware = hardware is not null
            ? GroupHardwareResolver.Resolve(controlPlan, FlowCapabilities.ExtractDemands(flow.Plan, recipe), hardware, issues)
            : [];
    }

    private static IReadOnlyList<GroupContactorBinding> ResolveContactorBindings(
        ControlPlan controlPlan, IReadOnlyList<PlcContactorType> requiredTypes, List<string> issues)
    {
        var list = new List<GroupContactorBinding>();
        var hasConflict = controlPlan.Conflict is not null;
        foreach (var ct in requiredTypes)
        {
            var res = controlPlan.GetContactor(ct.Code);
            if (res.Conflict is not null)
            {
                hasConflict = true;
                if (!issues.Contains(res.Conflict)) issues.Add(res.Conflict);
            }
            else if (res.Commands.Count == 0)
            {
                issues.Add($"配方需要“{ct.Label}”，但当前控制组未绑定，请在逻辑分区或点位表配置“启停”点并设为{ct.Label}。");
            }
            else
            {
                list.Add(new(ct.Code, ct.Label, res.Commands));
            }
        }
        return hasConflict ? [] : Array.AsReadOnly(list.ToArray());
    }

    private static (int Power, int Load) CountChannelRoles(
        IReadOnlyList<Guid> groupChannels, IReadOnlyList<ChannelTwin>? projectChannels)
    {
        if (groupChannels.Count == 0 || projectChannels is null || projectChannels.Count == 0) return (0, 0);
        var byId = projectChannels.ToDictionary(c => c.Id, c => c.Function);
        var (power, load) = (0, 0);
        foreach (var id in groupChannels)
        {
            if (!byId.TryGetValue(id, out var fn)) continue;
            if (fn == ChannelFunction.DcSupply) power++;
            else if (fn == ChannelFunction.Load) load++;
        }
        return (power, load);
    }
}
