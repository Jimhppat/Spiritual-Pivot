using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Recipes;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>控制台中控制组的柜体归属、配方与启动条件。</summary>
public sealed class ConsoleGroupItemTests
{
    private static readonly ConsoleRecipeOption Unbound = new("甲.burnin", new BurnInRecipe("甲", "产品"), Flow: null);

    [Fact]
    public void Group_IsShownOnlyInItsCabinets_AndIdleStatusIsEmpty()
    {
        using var spec = new OfflineControlProject();
        var item = Create(spec);

        Assert.True(item.IsIn(spec.Cabinet));
        Assert.False(item.IsIn(Guid.CreateVersion7()));
        Assert.Equal(("", false, false), (item.Status, item.CanStart, item.HasBlockingError));
    }

    [Fact]
    public void UseRecipe_UpdatesButtonText_AndClearsIt()
    {
        using var spec = new OfflineControlProject();
        var item = Create(spec);
        Assert.Equal("选择配方", item.RecipeText);

        var changed = new List<string?>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        item.UseRecipe(Unbound);
        Assert.Equal("甲 · 产品", item.RecipeText);
        Assert.Equal(("未绑定", "未设时长"), (item.Recipe?.FlowName, item.Recipe?.DurationText));
        Assert.Contains(nameof(item.RecipeText), changed);

        item.UseRecipe(null);
        Assert.Equal("选择配方", item.RecipeText);
    }

    [Fact]
    public async Task IncompleteRecipe_NeitherWarnsNorBlocksSimulatedStart()
    {
        using var spec = new OfflineControlProject(power: false);
        await using var runtime = Simulation.Start(spec.Channels);
        var item = Create(spec, runtime);

        item.UseRecipe(Unbound);
        item.Refresh();
        Assert.True(item.CanStart);
        Assert.False(item.HasBlockingError);
        Assert.Null(await item.StartAsync());
        // 目标经消息队列登记，稍后才生效。
        Assert.True(SpinWait.SpinUntil(
            () => spec.Channels[..3].All(id => runtime[id].Target is { OutputOn: true }), TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task ScopeConflict_StillBlocksStart_AndIsExplained()
    {
        using var spec = new OfflineControlProject(power: false);
        var editor = new TopologyEditor(spec.Project);
        editor.AddPoint(spec.Switch(100).Bind(new(PointOwnerKind.Physical, spec.Cabinet), PointRole.TestPower));
        editor.Save();

        await using var runtime = Simulation.Start(spec.Channels);
        var item = Create(spec, runtime);
        item.UseRecipe(Unbound);
        Assert.Equal(("范围冲突", false), (item.Status, item.CanStart));
        Assert.Contains("共用电源", item.BlockingError);
        await Assert.ThrowsAsync<InvalidOperationException>(item.StartAsync);
    }

    private static ConsoleGroupItemViewModel Create(OfflineControlProject spec, ChannelRuntime? runtime = null) =>
        new(new ControlPlanner(spec.Project).Resolve(spec.Group), runtime, recipe: null);
}
