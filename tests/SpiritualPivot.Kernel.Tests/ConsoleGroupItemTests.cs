using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Runs;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Runs;
using SpiritualPivot.Kernel.Topology;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>控制台中控制组的显示、按钮和启动条件。</summary>
public sealed class ConsoleGroupItemTests
{
    private static readonly ConsoleRecipeOption Unbound = new("甲.burnin", new BurnInRecipe("甲", "产品"), Flow: null);

    [Fact]
    public void WithoutSimulation_OnlyShowsProductsAndRecipe()
    {
        using var spec = new OfflineControlProject();
        var item = Create(spec);
        Assert.True(item.IsIn(spec.Cabinet));
        Assert.False(item.IsIn(Guid.CreateVersion7()));
        Assert.Equal(("", false, false, "选择配方"), (item.Status, item.CanStart, item.HasBlockingError, item.RecipeText));
        Assert.Empty(item.Products);

        var changed = new List<string?>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        item.UseRecipe(Unbound);
        Assert.Equal(("甲 · 产品", "未绑定", "未设时长"), (item.RecipeText, item.Recipe?.FlowName, item.Recipe?.DurationText));
        Assert.Equal(["初始化", "初始化", "初始化"], item.Products.Select(product => product.State));
        Assert.Contains(nameof(item.Products), changed);
        Assert.True(item.CanChange);

        item.UseRecipe(null);
        Assert.Empty(item.Products);
    }

    [Fact]
    public async Task SelfTest_LocksRecipeAndScan_ShowsWhoTakesPart_AndCanBeStopped()
    {
        using var spec = new OfflineControlProject(power: false);
        await using var runtime = Simulation.Start(spec.Channels);
        await using var runner = new GroupRunner(runtime);
        // 只有第一个产品扫齐。
        var item = Create(spec, runner, expected => expected.Keys.Take(1).ToDictionary(id => id, IReadOnlyList<string> (_) => ["SN"]));
        Assert.Equal(("仿真 · 未选配方", false), (item.Status, item.CanStart));

        var (recipe, flow) = RunRecipes.Create();
        runner.Initialize(new ControlPlanner(spec.Project).Resolve(spec.Group));
        item.UseRecipe(new("老化A.burnin", recipe, flow));
        Assert.True(Shows(item, "仿真 · 等待自检"));
        Assert.True(item is { CanStart: true, CanStop: false, CanChange: true });

        Assert.Null(await item.StartAsync());
        Assert.True(Shows(item, "仿真 · 自检中"));
        Assert.Equal(["自检中", "未扫码", "未扫码"], item.Products.Select(product => product.State));
        Assert.True(item is { CanStart: false, CanStop: true, CanChange: false, CanScan: false, StopConfirmation: null });

        Assert.Null(await item.StopAsync());
        Assert.Equal("仿真 · 等待自检", item.Status);
        Assert.True(item.CanChange);
    }

    [Fact]
    public async Task Start_ExplainsWhyItCannotRun_AndStaysWaiting()
    {
        using var spec = new OfflineControlProject(power: false);
        await using var runtime = Simulation.Start(spec.Channels);
        await using var runner = new GroupRunner(runtime);
        runner.Initialize(new ControlPlanner(spec.Project).Resolve(spec.Group));
        var item = Create(spec, runner, expected => expected.Keys.ToDictionary(id => id, IReadOnlyList<string> (_) => ["SN"]));
        item.UseRecipe(Unbound);
        Assert.True(Shows(item, "仿真 · 等待自检"));
        Assert.Contains("没有可运行的时序", (await Assert.ThrowsAsync<InvalidOperationException>(item.StartAsync)).Message);
        Assert.True(item.CanStart);

        var unscanned = Create(spec, runner, _ => []);
        var (recipe, flow) = RunRecipes.Create();
        unscanned.UseRecipe(new("老化A.burnin", recipe, flow));
        Assert.Contains("扫齐条码", (await Assert.ThrowsAsync<InvalidOperationException>(unscanned.StartAsync)).Message);
    }

    [Fact]
    public async Task ScopeConflict_BlocksStart_AndIsExplained()
    {
        using var spec = new OfflineControlProject(power: false);
        var editor = new TopologyEditor(spec.Project);
        editor.AddPoint(spec.Switch(100).Bind(new(PointOwnerKind.Physical, spec.Cabinet), PointRole.TestPower));
        editor.Save();

        await using var runtime = Simulation.Start(spec.Channels);
        await using var runner = new GroupRunner(runtime);
        runner.Initialize(new ControlPlanner(spec.Project).Resolve(spec.Group));
        var item = Create(spec, runner);
        item.UseRecipe(Unbound);
        Assert.Equal(("范围冲突", false), (item.Status, item.CanStart));
        Assert.Contains("共用电源", item.BlockingError);
    }

    [Fact]
    public async Task SharedProduct_FollowsTheRunningGroup_ThenTheLowestOneWithRecipe()
    {
        using var spec = new OfflineControlProject(power: false);
        var editor = new TopologyEditor(spec.Project);
        var above = editor.CreateGroup(NodeGroupKind.Control, "上级");
        editor.MoveGroup(NodeGroupKind.Control, spec.Group, above.Id);
        editor.Save();
        await using var runtime = Simulation.Start(spec.Channels);
        await using var runner = new GroupRunner(runtime);
        ConsoleGroupItemViewModel Of(Guid id) => Create(spec, runner, expected => expected.Keys.ToDictionary(key => key, IReadOnlyList<string> (_) => ["SN"]), id);
        var (parent, child, product) = (Of(above.Id), Of(spec.Group), spec.Layers[0]);
        ConsoleGroupItemViewModel[] groups = [parent, child];
        Assert.Null(ConsoleGroupItemViewModel.OwnerOf(groups));

        var (recipe, flow) = RunRecipes.Create();
        foreach (var id in new[] { above.Id, spec.Group }) runner.Initialize(new ControlPlanner(spec.Project).Resolve(id));
        parent.UseRecipe(new("上级.burnin", recipe, flow));
        Assert.Same(parent, ConsoleGroupItemViewModel.OwnerOf(groups));
        child.UseRecipe(new("下级.burnin", recipe, flow));
        Assert.Same(child, ConsoleGroupItemViewModel.OwnerOf(groups));

        Assert.True(Shows(parent, "仿真 · 等待自检"));
        Assert.Null(await parent.StartAsync());
        Assert.Same(parent, ConsoleGroupItemViewModel.OwnerOf(groups));
        Assert.Equal((RunProductState.SelfTesting, "上级.burnin"), (parent.StatusOf(product)!.State, parent.StatusOf(product)!.Recipe.FilePath));
    }

    [Fact]
    public void EveryProductState_HasOneTone_AndOnlyResultsAreColoured()
    {
        var product = new ConsoleProductViewModel(Guid.CreateVersion7(), "产品位1", 1, []);
        foreach (var state in Enum.GetValues<RunProductState>())
        {
            product.Show(state);
            var expected = state switch
            {
                RunProductState.SelfTesting or RunProductState.Aging => (true, false, false),
                RunProductState.SelfTestPassed or RunProductState.Pass => (false, true, false),
                RunProductState.SelfTestFailed or RunProductState.Fail => (false, false, true),
                _ => (false, false, false)
            };
            Assert.Equal((GroupRunText.Of(state), expected), (product.State, (product.IsRunning, product.IsPassed, product.IsFailed)));
        }
    }

    private static bool Shows(ConsoleGroupItemViewModel item, string status) => SpinWait.SpinUntil(() =>
    {
        item.Refresh();
        return item.Status == status;
    }, TimeSpan.FromSeconds(10));

    private static ConsoleGroupItemViewModel Create(OfflineControlProject spec, GroupRunner? runner = null,
        Func<IReadOnlyDictionary<Guid, int>, Dictionary<Guid, IReadOnlyList<string>>>? scans = null, Guid? group = null) =>
        new(new ControlPlanner(spec.Project).Resolve(group ?? spec.Group), runner,
            [.. spec.Layers[..3].Select((id, index) => new ConsoleProductViewModel(
                id, $"产品位{index + 1}", barcodeCount: 1, [new RunChannel(spec.Channels[index], ChannelFunction.DcSupply)]))],
            shared: [], recipe: null,
            expected => Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<string>>>(scans?.Invoke(expected) ?? []),
            () => FailDebouncePolicy.Default);
}
