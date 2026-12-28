using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>内核内置流程功能目录与分类测试。</summary>
public sealed class FlowFunctionsTests
{
    [Fact]
    public void BuiltInCatalog_ContainsPowerLoadAndWaitWithCategories()
    {
        Assert.Equal(
            [
                ("power", "电源", "上电", "下电"),
                ("load", "电子负载", "拉载", "卸载"),
                ("plc", "PLC", "吸合", "断开"),
                ("wait", "流程控制", "延时", null),
                ("hold", "流程控制", "保持运行", null)
            ],
            FlowFunctions.All.Select(item => (item.Code, item.Category, item.Name, item.PairName)));

        Assert.Same(FlowFunctions.Power, FlowFunctions.Find("power"));
        Assert.Same(FlowFunctions.Load, FlowFunctions.Find("load"));
        Assert.Same(FlowFunctions.Plc, FlowFunctions.Find("plc"));
        Assert.Same(FlowFunctions.Wait, FlowFunctions.Find("wait"));
        Assert.Same(FlowFunctions.Hold, FlowFunctions.Find("hold"));
        Assert.True(FlowFunctions.IsHold("hold"));
        Assert.False(FlowFunctions.IsHold("wait"));
        Assert.Empty(StepParameters.Of("plc", isEnd: false));
        Assert.Empty(StepParameters.Of("hold", isEnd: false));
        Assert.Null(FlowFunctions.Find("POWER"));
        Assert.Null(FlowFunctions.Find("reset"));
        Assert.Null(FlowFunctions.Find("charge"));
        Assert.Null(FlowFunctions.Find(null));

        Assert.Equal("上电", FlowFunctions.Power.TextOf(isEnd: false));
        Assert.Equal("下电", FlowFunctions.Power.TextOf(isEnd: true));
        Assert.Equal("拉载", FlowFunctions.Load.TextOf(isEnd: false));
        Assert.Equal("卸载", FlowFunctions.Load.TextOf(isEnd: true));
        Assert.Equal("吸合", FlowFunctions.Plc.TextOf(isEnd: false));
        Assert.Equal("断开", FlowFunctions.Plc.TextOf(isEnd: true));
        Assert.True(FlowFunctions.Plc.IsPair);
        Assert.Equal("延时", FlowFunctions.Wait.TextOf(isEnd: false));

        var openErrors = new List<string>();
        StepParameters.Validate(FlowFunctions.Plc, isEnd: false,
            new Dictionary<string, StepParamValue> { ["x"] = StepParamValue.FromNumber(1) }, (m, _) => openErrors.Add(m));
        Assert.Contains("不支持的参数“x”。", openErrors);
        var closeErrors = new List<string>();
        StepParameters.Validate(FlowFunctions.Plc, isEnd: true,
            new Dictionary<string, StepParamValue> { ["x"] = StepParamValue.FromNumber(1) }, (m, _) => closeErrors.Add(m));
        Assert.Contains("“断开”不能设置参数。", closeErrors);
        Assert.False(FlowFunctions.Wait.IsPair);
        Assert.Equal("保持运行", FlowFunctions.Hold.TextOf(isEnd: false));
        Assert.False(FlowFunctions.Hold.IsPair);
    }

    [Fact]
    public void CanInsert_EnforcesPairOpenCloseState_AndAllowsWaitAnywhere()
    {
        var empty = new HashSet<string>(StringComparer.Ordinal);
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Power, false, empty));
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Power, true, empty));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Plc, false, empty));
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Plc, true, empty));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Wait, false, empty));
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Wait, true, empty));

        var powered = new HashSet<string>(["power", "plc:main_power"], StringComparer.Ordinal);
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Power, false, powered));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Power, true, powered));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Plc, false, powered));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Plc, true, powered));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Load, false, powered));
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Load, true, powered));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Wait, false, powered));
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Wait, true, powered));

        var allPlcOpen = new HashSet<string>(
            PlcContactorTypes.All.Select(t => FlowFunctions.PairKey("plc", t.Code)),
            StringComparer.Ordinal);
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Plc, false, allPlcOpen));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Plc, true, allPlcOpen));
    }

    [Fact]
    public void PlcContactorCatalog_ProvidesStableCodesPairKeysAndStepDescriptions()
    {
        Assert.Equal(
            [
                ("main_power", "主电源接触器"),
                ("load_output", "负载输出接触器"),
                ("input_switch", "输入切换接触器"),
                ("auxiliary", "辅助接触器")
            ],
            PlcContactorTypes.All.Select(item => (item.Code, item.Label)));
        Assert.Same(PlcContactorTypes.MainPower, PlcContactorTypes.Default);
        Assert.Same(PlcContactorTypes.MainPower, PlcContactorTypes.Resolve(null));
        Assert.Same(PlcContactorTypes.LoadOutput, PlcContactorTypes.Find("load_output"));
        Assert.Null(PlcContactorTypes.Find("unknown"));

        Assert.Equal("plc:main_power", FlowFunctions.PairKey("plc", null));
        Assert.Equal("plc:load_output", FlowFunctions.PairKey("plc", "load_output"));
        Assert.Equal("power", FlowFunctions.PairKey("power", null));
        Assert.True(FlowFunctions.TryParsePairKey("plc:load_output", out var plcFn, out var ct));
        Assert.Same(FlowFunctions.Plc, plcFn);
        Assert.Same(PlcContactorTypes.LoadOutput, ct);
        Assert.Equal("吸合 · 主电源接触器", FlowFunctions.DescribeStep("plc", false, null));
        Assert.Equal("断开 · 负载输出接触器", FlowFunctions.DescribeStep("plc", true, "load_output"));
        Assert.Equal("上电", FlowFunctions.DescribeStep("power", false));
        Assert.Equal("吸合", FlowFunctions.DescribeStep("plc", false, " "));

        foreach (var invalidKey in new[] { null, "", "plc", "wait", "hold" })
            Assert.False(FlowFunctions.TryParsePairKey(invalidKey!, out _, out _));
    }
}
