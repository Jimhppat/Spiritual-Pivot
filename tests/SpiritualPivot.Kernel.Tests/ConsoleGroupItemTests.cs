using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Recipes;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>控制台中控制组的柜体归属与配方选择。</summary>
public sealed class ConsoleGroupItemTests
{
    private static readonly ConsoleRecipeOption First = Option("甲");
    private static readonly ConsoleRecipeOption Second = Option("乙");

    [Fact]
    public void Group_IsShownOnlyInItsCabinets()
    {
        using var spec = new OfflineControlProject();
        var item = Create(spec, ConsoleRecipeOption.None, out _);

        Assert.True(item.IsIn(spec.Cabinet));
        Assert.False(item.IsIn(Guid.CreateVersion7()));
    }

    [Fact]
    public void ChoosingRecipe_IsRemembered_AndRefreshedListNeverClearsIt()
    {
        using var spec = new OfflineControlProject();
        var item = Create(spec, ConsoleRecipeOption.None, out var remembered);
        Assert.Null(item.RecipePlan);

        item.SelectedRecipe = First;
        Assert.Equal([(spec.Group, First.FilePath)], remembered);
        Assert.Equal("甲", item.RecipePlan?.Recipe.Name);

        // 下拉列表换新时会先写回空值，不能当成用户清空。
        item.SelectedRecipe = null;
        Assert.Same(First, item.SelectedRecipe);
        item.UseRecipes([ConsoleRecipeOption.None, Second], Second);
        Assert.Equal([ConsoleRecipeOption.None, Second], item.RecipeOptions);
        Assert.Equal("乙", item.RecipePlan?.Recipe.Name);
        Assert.Single(remembered);

        item.SelectedRecipe = ConsoleRecipeOption.None;
        Assert.Equal((spec.Group, (string?)null), remembered[^1]);
        Assert.Null(item.RecipePlan);
    }

    private static ConsoleRecipeOption Option(string name) =>
        new($"{name}.burnin", name, new BurnInRecipe(name, "产品"), Flow: null);

    private static ConsoleGroupItemViewModel Create(
        OfflineControlProject spec, ConsoleRecipeOption selected, out List<(Guid Group, string? File)> remembered)
    {
        var calls = remembered = [];
        var hardware = new HardwareRouteContext(spec.Project.GetChannels(), spec.Project.GetChannelBindings(),
            spec.Project.GetBuses(), spec.Project.GetDevices(), _ => TestDevices.Smart);
        return new(new ControlPlanner(spec.Project).Resolve(spec.Group),
            new Dictionary<Guid, string> { [spec.Plc] = "测试 / PLC" }, hardware, runtime: null,
            [ConsoleRecipeOption.None, First, Second], selected, (group, file) => calls.Add((group, file)));
    }
}
