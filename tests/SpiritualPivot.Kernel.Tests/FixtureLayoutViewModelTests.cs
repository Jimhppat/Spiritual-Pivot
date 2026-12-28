using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>新建项目与拓扑页中的治具层数设置。</summary>
public sealed class FixtureLayoutViewModelTests : IDisposable
{
    private static readonly TopologyProfile Nested = TopologyProfile.Full with { AllowNestedFixtures = true };
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SpiritualPivot.FixtureLayout.");

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void NewProject_ListsOneRowPerFixtureLevel_AndZeroTurnsFixturesOff()
    {
        var viewModel = new NewProjectViewModel { ProjectName = "新项目" };
        Assert.Equal(1, viewModel.FixtureLevels);
        Assert.Equal(["柜体数量", "每柜层数", "每层槽位数", "每槽位治具数", "每治具产品位数"], Labels(viewModel.Counts));
        viewModel.Counts.Levels[^1].Input = "8";

        viewModel.FixtureLevels = 3;
        Assert.Equal(["每槽位治具数", "每治具二级治具数", "每二级治具三级治具数", "每三级治具产品位数"], Labels(viewModel.Counts)[3..]);
        Assert.Equal("8", viewModel.Counts.Levels[^1].Input);
        Assert.True(viewModel.CanCreate);
        Assert.True(viewModel.Plan!.Profile.AllowNestedFixtures);

        viewModel.FixtureLevels = 0;
        Assert.Equal("每槽位产品位数", Labels(viewModel.Counts)[^1]);
        Assert.Equal(new TopologyProfile(true, true, false), viewModel.Plan!.Profile);
        viewModel.Counts.Levels[0].Input = "0";
        Assert.False(viewModel.CanCreate);
        Assert.Contains("柜体数量", viewModel.Counts.Summary);
    }

    [Fact]
    public async Task Layout_StartsFromTheCurrentStructure_AndTellsWhatWillBeRemoved()
    {
        var page = await OpenAsync(new RegularTopologyPlan(Nested, [1, 1, 3, 2, 4]));
        page.Editor!.CreateChannel(page.Editor.EnumerateNodes(page.RootId).Last().Id);
        page.SelectedNode = page.Roots[0].Children[0].Children[0];
        var layout = new FixtureLayoutViewModel(page.Editor, page.SelectedNode);
        Assert.EndsWith("层01，3 个槽位", layout.Scope);
        Assert.Equal(1, layout.FixtureLevels);
        Assert.Equal(["2", "4"], layout.Counts.Levels.Select(level => level.Input));
        Assert.Equal("将移除 30 个节点和上面的 1 个通道及其映射，新增 30 个节点，含 24 个产品位。", layout.Counts.Summary);

        layout.FixtureLevels = 2;
        Assert.Equal(["2", "1", "4"], layout.Counts.Levels.Select(level => level.Input));
        layout.Counts.Levels[1].Input = "129";
        Assert.False(layout.CanApply);
        Assert.All(layout.Counts.Levels, level => Assert.Equal("—", level.Total));
        layout.Counts.Levels[1].Input = "3";
        Assert.True(layout.CanApply);
        Assert.Equal("72", layout.Counts.Levels[^1].Total);
    }

    [Fact]
    public async Task Rebuild_ShowsTheNewNodes_EvenWhenTheCountStaysTheSame()
    {
        var page = await OpenAsync(new RegularTopologyPlan(Nested, [1, 1, 2, 1, 2]));
        var layer = page.Roots[0].Children[0].Children[0];
        var slot = layer.Children[0];
        var untouched = layer.Children[1].Children[0].Id;
        var old = slot.Children[0].Id;
        page.SelectedNode = slot;
        Assert.True(page.HasFixtureHolders);
        page.RebuildFixtures(RegularTopologyPlan.ForFixtures(Nested, 2, [1, 3, 1], holders: 1));

        Assert.NotEqual(old, Assert.Single(slot.Children).Id);
        Assert.Equal(3, slot.Children[0].Children.Count);
        Assert.Equal(untouched, layer.Children[1].Children[0].Id);
        Assert.Equal("1", page.CountText);
        Assert.True(page.CanSave);
        page.SelectedNode = slot.Children[0];
        Assert.False(page.HasFixtureHolders);
        await page.SaveAsync();
        Assert.False(page.HasUnsavedChanges);
        Assert.Contains(new BarcodeSettingsViewModel(page).Defaults, item => item.Label == "二级治具");
        Assert.DoesNotContain(new BarcodeSettingsViewModel(page).Defaults, item => item.Label == "三级治具");
        Assert.Contains(new PointOwnerChoices(page.Editor!).Levels, level => level.Type == NodeType.Fixture2);
        Assert.DoesNotContain(new PointOwnerChoices(page.Editor!).Levels, level => level.Type == NodeType.Fixture3);
    }

    [Fact]
    public async Task ChildKind_CanBeChosenOnlyWhileTheNodeIsEmpty()
    {
        var page = await OpenAsync(new RegularTopologyPlan(Nested, [1, 1, 1, 1, 2]));
        var slot = page.Roots[0].Children[0].Children[0].Children[0];
        page.SelectedNode = slot;
        Assert.True(slot.HasChildKinds);
        Assert.False(slot.CanChangeChildKind);
        slot.ChildKind = new ChildKind(NodeType.ProductPosition);
        Assert.Equal("治具", slot.ChildTypeName);

        page.CountText = "0";
        Assert.True(await page.ApplyAsync(_ => Task.FromResult(true)));
        Assert.True(slot.CanChangeChildKind);
        slot.ChildKind = new ChildKind(NodeType.ProductPosition);
        Assert.Equal("产品位", slot.ChildTypeName);
        page.CountText = "3";
        Assert.True(await page.ApplyAsync(_ => Task.FromResult(true)));
        Assert.All(slot.Children, child => Assert.Equal(NodeType.ProductPosition, child.Type));
        Assert.False(page.Roots[0].HasChildKinds);
        Assert.False(slot.Children[0].HasChildKinds);
    }

    [Fact]
    public async Task BarcodeSettings_SaveDefaultsForNestedLevels()
    {
        var page = await OpenAsync(new RegularTopologyPlan(Nested, [1, 1, 1, 1, 1, 1], fixtureLevels: 2));
        var settings = new BarcodeSettingsViewModel(page);
        settings.Defaults.Single(item => item.Type == NodeType.Fixture2).Input = "3";
        await page.ApplyBarcodeDefaultsAsync(settings.TryBuildDefaults()!);
        Assert.Equal(3, page.BarcodeDefaults.Fixture2Count);

        await page.ApplyBarcodeBatchAsync(page.RootId, NodeType.Fixture2, 2);
        Assert.Equal(0, page.CountBarcodeTargets(page.RootId, NodeType.Fixture2, 2));
        Assert.Equal(1, page.CountBarcodeTargets(page.RootId, NodeType.Fixture, 2));
    }

    [Fact]
    public async Task SingleFixtureProject_ShowsNoNestedOptions()
    {
        var page = await OpenAsync(new RegularTopologyPlan(1, 1, 1, 1, 1));
        page.SelectedNode = page.Roots[0].Children[0].Children[0].Children[0];
        Assert.False(page.HasFixtureHolders);
        Assert.False(page.SelectedNode.HasChildKinds);
        Assert.False(new RegularTopologyViewModel("单层", page.Profile).CanChooseFixtureLevels);
        Assert.Equal(["柜体", "层", "槽位", "治具", "产品位"], new BarcodeSettingsViewModel(page).Defaults.Select(item => item.Label));
    }

    private async Task<TopologyPageViewModel> OpenAsync(RegularTopologyPlan plan)
    {
        var page = new TopologyPageViewModel();
        await page.LoadAsync(() => TopologyProject.Create(_directory.FullName, "拓扑", plan));
        return page;
    }

    private static string[] Labels(LevelCountsViewModel counts) => [.. counts.Levels.Select(level => level.Label)];
}
