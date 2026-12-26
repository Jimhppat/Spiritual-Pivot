using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>内核内置流程功能目录与分类测试。</summary>
public sealed class FlowFunctionsTests
{
    [Fact]
    public void BuiltInCatalog_ContainsOnlyPowerAndLoadWithCategories()
    {
        Assert.Equal(
            [("power", "电源", "上电", "下电"), ("load", "电子负载", "拉载", "卸载")],
            FlowFunctions.All.Select(item => (item.Code, item.Category, item.Name, item.PairName)));

        Assert.Same(FlowFunctions.Power, FlowFunctions.Find("power"));
        Assert.Same(FlowFunctions.Load, FlowFunctions.Find("load"));
        Assert.Null(FlowFunctions.Find("POWER"));
        Assert.Null(FlowFunctions.Find("reset"));
        Assert.Null(FlowFunctions.Find("charge"));
        Assert.Null(FlowFunctions.Find(null));

        Assert.Equal("上电", FlowFunctions.Power.TextOf(isEnd: false));
        Assert.Equal("下电", FlowFunctions.Power.TextOf(isEnd: true));
        Assert.Equal("拉载", FlowFunctions.Load.TextOf(isEnd: false));
        Assert.Equal("卸载", FlowFunctions.Load.TextOf(isEnd: true));
    }

    [Fact]
    public void CanInsert_EnforcesPairOpenCloseState()
    {
        var empty = new HashSet<string>(StringComparer.Ordinal);
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Power, false, empty));
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Power, true, empty));

        var powered = new HashSet<string>(["power"], StringComparer.Ordinal);
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Power, false, powered));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Power, true, powered));
        Assert.True(FlowFunctions.CanInsert(FlowFunctions.Load, false, powered));
        Assert.False(FlowFunctions.CanInsert(FlowFunctions.Load, true, powered));
    }
}
