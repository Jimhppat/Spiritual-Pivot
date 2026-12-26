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
        Assert.Empty(StepParameters.Of("wait", isEnd: false));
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

        Assert.Equal([("ms", "毫秒"), ("s", "秒")], StepParameters.DelayUnitChoices.Select(c => (c.Code, c.Label)));
        Assert.True(StepParameters.IsValidDurationUnit("s"));
        Assert.True(StepParameters.IsValidDurationUnit("min"));
        Assert.True(StepParameters.IsValidDurationUnit("h"));
        Assert.False(StepParameters.IsValidDurationUnit("ms"));
        Assert.False(StepParameters.IsValidDurationUnit(null));

        Assert.True(StepParameters.IsValidDelayUnit("ms"));
        Assert.True(StepParameters.IsValidDelayUnit("s"));
        Assert.True(StepParameters.IsValidDelayUnit("min"));
        Assert.True(StepParameters.IsValidDelayUnit("h"));
        Assert.False(StepParameters.IsValidDelayUnit("us"));
        Assert.False(StepParameters.IsValidDelayUnit(null));

        Assert.True(StepParameters.TryConvertDurationSeconds(StepParamValue.FromNumber(10), "min", out var convMin));
        Assert.Equal(600d, convMin);
        Assert.False(StepParameters.TryConvertDurationSeconds(StepParamValue.FromNumber(0), "s", out _));
        Assert.False(StepParameters.TryConvertDurationSeconds(StepParamValue.FromNumber(10), "ms", out _));
        Assert.False(StepParameters.TryConvertDurationSeconds(StepParamValue.FromNumber(double.MaxValue), "h", out _));

        Assert.True(StepParameters.TryConvertDelaySeconds(StepParamValue.FromNumber(500), "ms", out var delayMs));
        Assert.Equal(0.5d, delayMs);
        Assert.True(StepParameters.TryConvertDelaySeconds(StepParamValue.FromNumber(2), "s", out var delaySec));
        Assert.Equal(2d, delaySec);
        Assert.True(StepParameters.TryConvertDelaySeconds(StepParamValue.FromNumber(1.5), "min", out var delayLegacyMin));
        Assert.Equal(90d, delayLegacyMin);
        Assert.False(StepParameters.TryConvertDelaySeconds(StepParamValue.FromNumber(0), "ms", out _));
        Assert.False(StepParameters.TryConvertDelaySeconds(StepParamValue.FromNumber(10), "us", out _));
        Assert.False(StepParameters.TryConvertDelaySeconds(StepParamValue.FromNumber(double.MaxValue), "h", out _));

        Assert.Equal("0s", StepParameters.FormatDuration(0));
        Assert.Equal("200ms", StepParameters.FormatDuration(0.2));
        Assert.Equal("500ms", StepParameters.FormatDuration(0.5));
        Assert.Equal("1s", StepParameters.FormatDuration(0.9999999));
        Assert.Equal("1.5s", StepParameters.FormatDuration(1.5));
        Assert.Equal("30s", StepParameters.FormatDuration(30));
        Assert.Equal("1m", StepParameters.FormatDuration(60));
        Assert.Equal("1m 30s", StepParameters.FormatDuration(90));
        Assert.Equal("1h 30m", StepParameters.FormatDuration(5400));
        Assert.Equal("1h 1m 5s", StepParameters.FormatDuration(3665));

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

        // 延时步骤不属于硬件模块参数，传入任何参数键均被拒绝。
        Expect(FlowFunctions.Wait, false, "不支持的参数“duration”。", "duration",
            new() { ["duration"] = StepParamValue.FromNumber(10) });
        Expect(FlowFunctions.Wait, true, "“延时”不能设置参数。", null,
            new() { ["duration"] = StepParamValue.FromNumber(10) });
    }

    [Theory]
    [InlineData(double.MaxValue)]
    [InlineData(1e18)]
    public void FormatDuration_ExtremeLargeSeconds_ReturnsFiniteHourString(double seconds)
    {
        var formatted = StepParameters.FormatDuration(seconds);
        Assert.EndsWith("h", formatted, StringComparison.Ordinal);
        Assert.DoesNotContain("NaN", formatted, StringComparison.Ordinal);
        Assert.DoesNotContain("Infinity", formatted, StringComparison.Ordinal);
        Assert.DoesNotContain("-", formatted, StringComparison.Ordinal);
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
