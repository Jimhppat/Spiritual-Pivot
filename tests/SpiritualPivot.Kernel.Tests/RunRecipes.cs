using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>自检与老化测试共用的上电加拉载配方。</summary>
internal static class RunRecipes
{
    /// <param name="stages">每段的秒数和电压上下限，不填时为 100 秒、11 到 13 V。</param>
    /// <param name="volts">上电电压，不填时不写参数。</param>
    /// <param name="load">拉载步骤的参数。</param>
    public static (BurnInRecipe Recipe, TestFlow Flow) Create(
        (double Seconds, double? Min, double? Max)[]? stages = null, double? volts = null, Dictionary<string, StepParamValue>? load = null)
    {
        var power = new PlanStep(FlowFunctions.Power.Code);
        var pull = new PlanStep(FlowFunctions.Load.Code);
        var flow = new TestFlow(Guid.CreateVersion7(), "上电拉载", new StepPlan(
        [
            power, pull, new PlanStep(FlowFunctions.Hold.Code),
            new PlanStep(FlowFunctions.Load.Code, isEnd: true), new PlanStep(FlowFunctions.Power.Code, isEnd: true)
        ]));

        var packs = (stages ?? [(100, 11, 13)]).Select((stage, index) =>
        {
            var supply = new Dictionary<string, StepParamValue>();
            if (volts is { } value) supply[StepParameters.VoltageKey] = StepParamValue.FromNumber(value);
            if (stage.Min is { } min) supply[StepParameters.VoltageMinKey] = StepParamValue.FromNumber(min);
            if (stage.Max is { } max) supply[StepParameters.VoltageMaxKey] = StepParamValue.FromNumber(max);
            var steps = new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>();
            if (supply.Count > 0) steps[power.StepId] = supply;
            if (load is not null) steps[pull.StepId] = load;
            return (stage.Seconds, Pack: new RecipeParameterPack(Guid.CreateVersion7(), $"参数{index + 1}", steps));
        }).ToArray();

        return (new BurnInRecipe("老化A", "型号X")
        {
            FlowId = flow.Id,
            ParameterPacks = [.. packs.Select(item => item.Pack)],
            ScheduleGroups = packs.Length == 0 ? [] :
            [
                new(Guid.CreateVersion7(), "组1",
                    [.. packs.Select(item => new RecipeStage(item.Pack.Id, StepParamValue.FromNumber(item.Seconds), "s"))])
            ]
        }, flow);
    }
}
