using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>内核内置流程功能目录与互斥插入规则测试。</summary>
public sealed class FlowFunctionsTests
{
    [Fact]
    public void BuiltInCatalog_HasExpectedUniqueEntries_AndLookupWorks()
    {
        Assert.Equal(
            ["power", "dc_supply", "load", "charge", "discharge", "reset", "zone_temperature"],
            FlowFunctions.All.Select(item => item.Code));
        Assert.Equal(FlowFunctions.All.Count, FlowFunctions.All.Select(item => item.Code).Distinct(StringComparer.Ordinal).Count());

        var allNames = FlowFunctions.All.SelectMany(item => item.IsPair ? [item.Name, item.PairName!] : new[] { item.Name }).ToArray();
        Assert.Equal(allNames.Length, allNames.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        Assert.Same(FlowFunctions.Load, FlowFunctions.Find("load"));
        Assert.Null(FlowFunctions.Find("LOAD"));
        Assert.Null(FlowFunctions.Find("unknown"));
        Assert.Null(FlowFunctions.Find(null));

        Assert.Equal("拉载", FlowFunctions.Load.TextOf(isEnd: false));
        Assert.Equal("卸载", FlowFunctions.Load.TextOf(isEnd: true));
        Assert.Equal("复位", FlowFunctions.Reset.TextOf(isEnd: false));
        Assert.Equal("温区设定", FlowFunctions.ZoneTemperature.TextOf(isEnd: false));
    }

    [Fact]
    public void CanInsert_EnforcesPairStateAndChargeDischargeMutualExclusion()
    {
        var empty = new HashSet<string>(StringComparer.Ordinal);
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Power, false, empty));
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Power, true, empty));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Reset, false, empty));
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Reset, true, empty));

        var charging = new HashSet<string>(["charge"], StringComparer.Ordinal);
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Charge, false, charging));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Charge, true, charging));
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Discharge, false, charging));
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Discharge, true, charging));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Load, false, charging));

        var discharging = new HashSet<string>(["discharge"], StringComparer.Ordinal);
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Charge, false, discharging));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Discharge, true, discharging));
    }
}
