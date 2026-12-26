using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>源与载步骤参数定义、上下限校验与摘要格式化测试。</summary>
public sealed class StepParametersTests
{
    [Fact]
    public void DefinitionsUnitsAndSummary_MatchPowerAndLoadSpecs()
    {
        Assert.Equal(["voltage", "currentLimit", "voltageMin", "voltageMax", "currentMin", "currentMax"],
            StepParameters.Of("power", isEnd: false).Select(s => s.Key));
        Assert.Equal(["mode", "value", "voltageMin", "voltageMax", "currentMin", "currentMax"],
            StepParameters.Of("load", isEnd: false).Select(s => s.Key));
        Assert.Equal(["duration", "unit"], StepParameters.Of("wait", isEnd: false).Select(s => s.Key));
        Assert.Empty(StepParameters.Of("power", isEnd: true));
        Assert.Empty(StepParameters.Of("load", isEnd: true));
        Assert.Empty(StepParameters.Of("wait", isEnd: true));

        var valueSpec = StepParameters.Of("load", isEnd: false)[1];
        Assert.Equal("A", StepParameters.UnitOf("load", valueSpec, "CC"));
        Assert.Equal("V", StepParameters.UnitOf("load", valueSpec, "CV"));
        Assert.Equal("W", StepParameters.UnitOf("load", valueSpec, "CP"));
        Assert.Equal("Ω", StepParameters.UnitOf("load", valueSpec, "CR"));
        Assert.Equal("A", StepParameters.UnitOf("load", valueSpec, "LED"));
        Assert.Equal("", StepParameters.UnitOf("load", valueSpec, null));

        var durationSpec = StepParameters.Of("wait", isEnd: false)[0];
        Assert.Equal("s", StepParameters.UnitOf("wait", durationSpec, "s"));
        Assert.Equal("min", StepParameters.UnitOf("wait", durationSpec, "min"));
        Assert.Equal("h", StepParameters.UnitOf("wait", durationSpec, "h"));
        Assert.Equal("", StepParameters.UnitOf("wait", durationSpec, null));

        Assert.True(StepParameters.IsValidDurationUnit("s"));
        Assert.True(StepParameters.IsValidDurationUnit("min"));
        Assert.True(StepParameters.IsValidDurationUnit("h"));
        Assert.False(StepParameters.IsValidDurationUnit("ms"));
        Assert.False(StepParameters.IsValidDurationUnit(null));

        Assert.True(StepParameters.TryConvertDurationSeconds(StepParamValue.FromNumber(10), "min", out var convMin));
        Assert.Equal(600d, convMin);
        Assert.False(StepParameters.TryConvertDurationSeconds(StepParamValue.FromNumber(0), "s", out _));
        Assert.False(StepParameters.TryConvertDurationSeconds(StepParamValue.FromNumber(10), "ms", out _));
        Assert.False(StepParameters.TryConvertDurationSeconds(StepParamValue.FromNumber(double.MaxValue), "h", out _));

        Assert.True(StepParameters.TryGetDurationSeconds(new Dictionary<string, StepParamValue> { ["duration"] = StepParamValue.FromNumber(30) }, out var secDefault));
        Assert.Equal(30d, secDefault);
        Assert.True(StepParameters.TryGetDurationSeconds(new Dictionary<string, StepParamValue> { ["duration"] = StepParamValue.FromNumber(2.5), ["unit"] = StepParamValue.FromText("min") }, out var secMin));
        Assert.Equal(150d, secMin);
        Assert.True(StepParameters.TryGetDurationSeconds(new Dictionary<string, StepParamValue> { ["duration"] = StepParamValue.FromNumber(1.5), ["unit"] = StepParamValue.FromText("h") }, out var secHour));
        Assert.Equal(5400d, secHour);

        Assert.Equal("0s", StepParameters.FormatDuration(0));
        Assert.Equal("30s", StepParameters.FormatDuration(30));
        Assert.Equal("1m", StepParameters.FormatDuration(60));
        Assert.Equal("1m 30s", StepParameters.FormatDuration(90));
        Assert.Equal("1h 30m", StepParameters.FormatDuration(5400));
        Assert.Equal("1h 1m 5s", StepParameters.FormatDuration(3665));

        Assert.Equal("2m 30s", StepParameters.FormatSummary("wait", false, new Dictionary<string, StepParamValue>
        {
            ["duration"] = StepParamValue.FromNumber(2.5),
            ["unit"] = StepParamValue.FromText("min")
        }));

        var powerParams = new Dictionary<string, StepParamValue>
        {
            ["voltage"] = StepParamValue.FromNumber(12),
            ["currentLimit"] = StepParamValue.FromNumber(5),
            ["voltageMin"] = StepParamValue.FromNumber(11.4),
            ["voltageMax"] = StepParamValue.FromNumber(12.6),
            ["currentMin"] = StepParamValue.FromNumber(0),
            ["currentMax"] = StepParamValue.FromNumber(6)
        };
        Assert.Equal("12 V · 5 A · V:11.4~12.6V · I:0~6A", StepParameters.FormatSummary("power", false, powerParams));

        var loadParams = new Dictionary<string, StepParamValue>
        {
            ["mode"] = StepParamValue.FromText("CC"),
            ["value"] = StepParamValue.FromNumber(2.5),
            ["voltageMin"] = StepParamValue.FromNumber(10),
            ["currentMax"] = StepParamValue.FromNumber(3)
        };
        Assert.Equal("恒流 2.5 A · V>=10V · I<=3A", StepParameters.FormatSummary("load", false, loadParams));
    }

    [Fact]
    public void Validate_ChecksSetpointsLimitsRangesAndClosingSteps()
    {
        // 空参数、下限为 0、下限等于上限均合法。
        Assert.Empty(Validate(FlowFunctions.Power, false, new Dictionary<string, StepParamValue>
        {
            ["voltage"] = StepParamValue.FromNumber(24),
            ["currentLimit"] = StepParamValue.FromNumber(3.5),
            ["voltageMin"] = StepParamValue.FromNumber(0),
            ["voltageMax"] = StepParamValue.FromNumber(26),
            ["currentMin"] = StepParamValue.FromNumber(2),
            ["currentMax"] = StepParamValue.FromNumber(2)
        }));
        Assert.Empty(Validate(FlowFunctions.Load, false, new Dictionary<string, StepParamValue>()));

        // 设定值与上限禁止 <= 0，下限禁止 < 0，支持下限为 0，并拦截下限 > 上限。
        Expect(FlowFunctions.Power, false, "“输出电压”须为大于 0 的数值。", "voltage",
            new() { ["voltage"] = StepParamValue.FromNumber(0) });
        Expect(FlowFunctions.Power, false, "“限流”须为大于 0 的数值。", "currentLimit",
            new() { ["currentLimit"] = StepParamValue.FromNumber(-1) });
        Expect(FlowFunctions.Power, false, "“输出电压”须为大于 0 的数值。", "voltage",
            new() { ["voltage"] = StepParamValue.FromNumber(double.NaN) });
        Expect(FlowFunctions.Power, false, "“电压下限”须为不小于 0 的数值。", "voltageMin",
            new() { ["voltageMin"] = StepParamValue.FromNumber(-0.1) });
        Expect(FlowFunctions.Power, false, "“电压上限”须为大于 0 的数值。", "voltageMax",
            new() { ["voltageMax"] = StepParamValue.FromNumber(0) });
        Expect(FlowFunctions.Load, false, "“电流下限”须为不小于 0 的数值。", "currentMin",
            new() { ["currentMin"] = StepParamValue.FromNumber(-2) });
        Expect(FlowFunctions.Load, false, "“电流上限”须为大于 0 的数值。", "currentMax",
            new() { ["currentMax"] = StepParamValue.FromNumber(0) });
        Expect(FlowFunctions.Power, false, "“电压下限”不能大于“电压上限”。", "voltageMin",
            new() { ["voltageMin"] = StepParamValue.FromNumber(15), ["voltageMax"] = StepParamValue.FromNumber(12) });
        Expect(FlowFunctions.Load, false, "“电流下限”不能大于“电流上限”。", "currentMin",
            new() { ["currentMin"] = StepParamValue.FromNumber(5), ["currentMax"] = StepParamValue.FromNumber(3) });
        Expect(FlowFunctions.Load, false, "“模式”不支持“AC”。", "mode",
            new() { ["mode"] = StepParamValue.FromText("AC") });
        Expect(FlowFunctions.Load, false, "设置“设定值”前须先选择“模式”。", "mode",
            new() { ["value"] = StepParamValue.FromNumber(1.5) });
        Expect(FlowFunctions.Power, false, "不支持的参数“temp”。", "temp",
            new() { ["temp"] = StepParamValue.FromNumber(25) });
        Expect(FlowFunctions.Power, true, "“下电”不能设置参数。", null,
            new() { ["voltage"] = StepParamValue.FromNumber(12) });

        // 时间步骤支持缺省单位按秒计算，拦截非正数、非法单位与溢出。
        Assert.Empty(Validate(FlowFunctions.Wait, false, new() { ["duration"] = StepParamValue.FromNumber(15) }));
        Assert.Empty(Validate(FlowFunctions.Wait, false, new() { ["duration"] = StepParamValue.FromNumber(2), ["unit"] = StepParamValue.FromText("h") }));
        Expect(FlowFunctions.Wait, false, "“时长”须为大于 0 的数值。", "duration",
            new() { ["duration"] = StepParamValue.FromNumber(0) });
        Expect(FlowFunctions.Wait, false, "“时长”须为大于 0 的数值。", "duration",
            new() { ["duration"] = StepParamValue.FromNumber(double.NaN) });
        Expect(FlowFunctions.Wait, false, "“单位”不支持“ms”。", "unit",
            new() { ["duration"] = StepParamValue.FromNumber(10), ["unit"] = StepParamValue.FromText("ms") });
        Expect(FlowFunctions.Wait, false, "“时长”换算后超出可计算范围。", "duration",
            new() { ["duration"] = StepParamValue.FromNumber(double.MaxValue), ["unit"] = StepParamValue.FromText("h") });
        Expect(FlowFunctions.Wait, true, "“保持 / 延时”不能设置参数。", null,
            new() { ["duration"] = StepParamValue.FromNumber(10) });
    }

    private static List<(string Message, string? Key)> Validate(
        FlowFunction function, bool isEnd, Dictionary<string, StepParamValue> values)
    {
        var problems = new List<(string, string?)>();
        StepParameters.Validate(function, isEnd, values, (msg, key) => problems.Add((msg, key)));
        return problems;
    }

    private static void Expect(
        FlowFunction function, bool isEnd, string message, string? paramKey, Dictionary<string, StepParamValue> values)
    {
        var problem = Assert.Single(Validate(function, isEnd, values));
        Assert.Equal((message, paramKey), problem);
    }
}
