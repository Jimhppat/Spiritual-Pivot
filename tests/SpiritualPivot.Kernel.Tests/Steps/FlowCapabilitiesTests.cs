using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>流程功能与通道功能、工作模式静态桥接测试。</summary>
public sealed class FlowCapabilitiesTests
{
    [Fact]
    public void StaticMaps_CoverPowerLoadAndAllLoadModes_AndRejectUnknown()
    {
        Assert.Equal(ChannelFunction.DcSupply, FlowCapabilities.ChannelFunctionOf("power"));
        Assert.Equal(ChannelFunction.Load, FlowCapabilities.ChannelFunctionOf("load"));
        Assert.Null(FlowCapabilities.ChannelFunctionOf("plc"));
        Assert.Null(FlowCapabilities.ChannelFunctionOf("wait"));
        Assert.Null(FlowCapabilities.ChannelFunctionOf("hold"));
        Assert.Null(FlowCapabilities.ChannelFunctionOf("unknown"));
        Assert.Null(FlowCapabilities.ChannelFunctionOf(null));

        Assert.Equal(FunctionMode.LoadConstantCurrent, FlowCapabilities.LoadModeOf("CC"));
        Assert.Equal(FunctionMode.LoadConstantVoltage, FlowCapabilities.LoadModeOf("CV"));
        Assert.Equal(FunctionMode.LoadConstantPower, FlowCapabilities.LoadModeOf("CP"));
        Assert.Equal(FunctionMode.LoadConstantResistance, FlowCapabilities.LoadModeOf("CR"));
        Assert.Equal(FunctionMode.LoadLed, FlowCapabilities.LoadModeOf("LED"));
        Assert.Null(FlowCapabilities.LoadModeOf("cc"));
        Assert.Null(FlowCapabilities.LoadModeOf(""));
        Assert.Null(FlowCapabilities.LoadModeOf(null));
    }

    [Fact]
    public void ExtractDemands_CollectsNestedScheduledModes_AndIgnoresUnreferencedPacks()
    {
        var powerOn = new PlanStep(FlowFunctions.Power.Code, false);
        var loadOn = new PlanStep(FlowFunctions.Load.Code, false);
        var plan = new StepPlan([
            new PlanStep(FlowFunctions.Plc.Code, false),
            powerOn,
            loadOn,
            new PlanStep(FlowFunctions.Hold.Code, false),
            new PlanStep(FlowFunctions.Load.Code, true),
            new PlanStep(FlowFunctions.Power.Code, true),
            new PlanStep(FlowFunctions.Plc.Code, true)
        ]);

        var ccPack = new RecipeParameterPack(Guid.CreateVersion7(), "恒流包",
            new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
            {
                [loadOn.StepId] = new Dictionary<string, StepParamValue>
                {
                    [StepParameters.LoadModeKey] = StepParamValue.FromText("CC")
                }
            });
        var cpPack = new RecipeParameterPack(Guid.CreateVersion7(), "恒功率包",
            new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
            {
                [loadOn.StepId] = new Dictionary<string, StepParamValue>
                {
                    [StepParameters.LoadModeKey] = StepParamValue.FromText("CP")
                }
            });
        var unusedLedPack = new RecipeParameterPack(Guid.CreateVersion7(), "未引用LED包",
            new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
            {
                [loadOn.StepId] = new Dictionary<string, StepParamValue>
                {
                    [StepParameters.LoadModeKey] = StepParamValue.FromText("LED")
                }
            });

        var recipe = new BurnInRecipe("多模式测试", "SP-CAP")
        {
            FlowId = Guid.CreateVersion7(),
            ParameterPacks = [ccPack, cpPack, unusedLedPack],
            ScheduleGroups =
            [
                new(Guid.CreateVersion7(), "组1",
                [
                    new RecipeStageLoop(2,
                    [
                        new RecipeStage(ccPack.Id, StepParamValue.FromNumber(10), "min"),
                        new RecipeStage(cpPack.Id, StepParamValue.FromNumber(5), "min")
                    ])
                ])
            ]
        };

        var demands = FlowCapabilities.ExtractDemands(plan, recipe);
        Assert.Equal(2, demands.Count);
        Assert.Equal(("power", "电源", ChannelFunction.DcSupply), (demands[0].FunctionCode, demands[0].Category, demands[0].ChannelFunction));
        Assert.Equal([FunctionMode.VoltageSource], demands[0].RequiredModes);
        Assert.Equal(("load", "电子负载", ChannelFunction.Load), (demands[1].FunctionCode, demands[1].Category, demands[1].ChannelFunction));
        Assert.Equal([FunctionMode.LoadConstantCurrent, FunctionMode.LoadConstantPower], demands[1].RequiredModes);

        // 未填负载模式或未传配方时，RequiredModes 为空；纯 PLC 流程需求为空。
        var blankPack = new RecipeParameterPack(Guid.CreateVersion7(), "空包");
        var blankRecipe = new BurnInRecipe("空参数", "SP-CAP")
        {
            ParameterPacks = [blankPack],
            ScheduleGroups = [new(Guid.CreateVersion7(), "组1", [new RecipeStage(blankPack.Id, StepParamValue.FromNumber(5), "min")])]
        };
        Assert.Empty(FlowCapabilities.ExtractDemands(plan, blankRecipe)[1].RequiredModes);
        Assert.Empty(FlowCapabilities.ExtractDemands(plan)[1].RequiredModes);

        var plcOnly = new StepPlan([new PlanStep(FlowFunctions.Plc.Code, false), new PlanStep(FlowFunctions.Plc.Code, true)]);
        Assert.Empty(FlowCapabilities.ExtractDemands(plcOnly, recipe));
    }
}
