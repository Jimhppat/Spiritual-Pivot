using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Runs;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>产品信息、详情内容与监控页选择行为的测试。</summary>
public sealed class MonitorProductInfoTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SpiritualPivot.MonitorProduct.");

    public void Dispose() => _directory.Delete(recursive: true);

    [Theory]
    [MemberData(nameof(TopologyProfileTests.Profiles), MemberType = typeof(TopologyProfileTests))]
    public void EveryProfile_ListsEachProductWithFullPathAndDisplayOrder(bool layer, bool slot, bool fixture)
    {
        var profile = new TopologyProfile(layer, slot, fixture);
        var project = CreateProject(profile, [.. profile.EnabledLevels.Select(_ => 2)]);
        var monitor = Attach(project);

        var depth = profile.EnabledLevels.Count();
        foreach (var product in monitor.Cabinets.SelectMany(cabinet => cabinet.Layers).SelectMany(item => item.Products))
        {
            var info = monitor.GetProductInfo(product.NodeId)!;
            Assert.Equal(product.PhysicalIndex, info.PhysicalIndex);
            Assert.Equal(depth, info.PhysicalPath.Split(" / ").Length);
            Assert.EndsWith(info.Name, info.PhysicalPath);
        }
        Assert.Equal(1 << depth, ProductsOf(project).Count(id => monitor.GetProductInfo(id) is not null));
        Assert.Null(monitor.GetProductInfo(Guid.CreateVersion7()));
    }

    [Fact]
    public void Ownership_FollowsDirectAndAncestorMembers_AndKeepsNestedGroupPath()
    {
        var project = CreateProject(new TopologyProfile(true, false, false), [1, 3, 2]);
        var editor = new TopologyEditor(project);
        var layers = editor.GetChildren(editor.GetChildren(editor.Root.Id)[0].Id);
        var parent = editor.CreateGroup(NodeGroupKind.Control, "总组");
        var child = editor.CreateChildGroup(NodeGroupKind.Control, parent.Id, "子组");
        editor.AddToGroup(NodeGroupKind.Control, child.Id, [layers[0].Id]);
        var direct = editor.GetChildren(layers[1].Id)[0].Id;
        var single = editor.CreateGroup(NodeGroupKind.Control, "单独");
        editor.AddToGroup(NodeGroupKind.Control, single.Id, [direct]);
        var zone = editor.CreateGroup(NodeGroupKind.TemperatureZone, "温区A");
        editor.AddToGroup(NodeGroupKind.TemperatureZone, zone.Id, [layers[1].Id]);
        editor.Save();
        var monitor = Attach(project);

        var inherited = monitor.GetProductInfo(editor.GetChildren(layers[0].Id)[1].Id)!;
        Assert.Equal((child.Id, "总组 / 子组", null), (inherited.ControlGroupId, inherited.ControlGroupPath, inherited.TemperatureZonePath));
        var own = monitor.GetProductInfo(direct)!;
        Assert.Equal((single.Id, "单独", "温区A"), (own.ControlGroupId, own.ControlGroupPath, own.TemperatureZonePath));
        var none = monitor.GetProductInfo(editor.GetChildren(layers[2].Id)[0].Id)!;
        Assert.Equal((null, null, null), (none.ControlGroupId, none.ControlGroupPath, none.TemperatureZonePath));
    }

    [Fact]
    public async Task StatusAndRecipe_AreReadOnDemand_ForEachProduct()
    {
        var project = CreateProject(new TopologyProfile(false, false, false), [1, 2]);
        var products = ProductsOf(project);
        var editor = new TopologyEditor(project);
        var parent = editor.CreateGroup(NodeGroupKind.Control, "总组");
        var child = editor.CreateChildGroup(NodeGroupKind.Control, parent.Id, "子组");
        editor.AddToGroup(NodeGroupKind.Control, child.Id, [products[0]]);
        editor.Save();
        MonitorProductStatus? status = null;
        var monitor = Attach(project);
        Assert.Equal(("空闲", ProductTone.Plain), monitor.StateOf(products[0]));
        monitor.ConfigureSources(id => id == products[0] ? status : null, () => null, () => Source(project));
        await monitor.RefreshScansAsync();

        Assert.Equal("未选择配方", Preview(monitor, products[0], "配方"));
        Assert.Equal("未分配控制组", Preview(monitor, products[1], "配方"));

        // 没有绑定流程也照实显示，不做校验。
        status = new(RunProductState.Aging, new("老化A.burnin", new BurnInRecipe("老化A", "型号X"), Flow: null));
        Assert.Equal((("老化中", ProductTone.Running), ("空闲", ProductTone.Plain)), (monitor.StateOf(products[0]), monitor.StateOf(products[1])));
        Assert.Equal(("老化中", "空闲"), (Preview(monitor, products[0], "状态"), Preview(monitor, products[1], "状态")));
        Assert.Equal("老化A", Preview(monitor, products[0], "配方"));
        var recipe = monitor.DescribeProduct(products[0])!.Recipe.ToDictionary(field => field.Label, field => field.Value);
        Assert.Equal(["配方", "适用产品", "测试流程", "总时长"], recipe.Keys);
        Assert.Equal(("型号X", "未绑定", "未设时长"), (recipe["适用产品"], recipe["测试流程"], recipe["总时长"]));

        status = null;
        Assert.Equal(("未选择配方", "空闲"), (Preview(monitor, products[0], "配方"), monitor.StateOf(products[0]).Text));
    }

    [Fact]
    public async Task Barcodes_DistinguishEveryState()
    {
        var project = CreateProject(new TopologyProfile(false, false, false), [1, 3]);
        var products = ProductsOf(project);
        var editor = new TopologyEditor(project);
        editor.SetBarcodeCount(products[..2], 2);
        editor.Save();
        var monitor = Attach(project);
        Assert.Equal("读取中", Preview(monitor, products[0], "SN"));

        var session = ScanSession.Create(project.SnapshotTree(), products[0]);
        using (var store = SqliteScanSessionStore.Create(project.DatabaseFilePath, session))
            store.SaveBarcode(new(products[0], 2), "SN-0002", DateTimeOffset.UtcNow);
        monitor.ConfigureSources(_ => null, () => null, () => Source(project));
        await monitor.RefreshScansAsync();

        Assert.Equal("SN-0002　1 / 2", Preview(monitor, products[0], "SN"));
        Assert.Equal("未扫码", Preview(monitor, products[1], "SN"));
        Assert.Equal("未配置条码", Preview(monitor, products[2], "SN"));
        var rows = monitor.DescribeProduct(products[0])!.Barcodes;
        Assert.Equal([new("SN 1", "未扫码"), new("SN 2", "SN-0002"), new("已扫", "1 / 2")], rows.Take(3));
        Assert.Contains($"{session.SessionId:D}", rows[3].Value);

        monitor.ConfigureSources(_ => null, () => null, () => throw new InvalidOperationException());
        await monitor.RefreshScansAsync();
        Assert.Equal("无法读取", Preview(monitor, products[0], "SN"));
    }

    [Fact]
    public async Task Channels_ShowMappingAndPhase_OnlyWhenRuntimeExists()
    {
        var project = CreateProject(new TopologyProfile(false, false, false), [1, 2]);
        var products = ProductsOf(project);
        var editor = new TopologyEditor(project);
        var mapped = editor.CreateChannel(products[0], "主路");
        editor.CreateChannel(products[0], "备用");
        var bus = editor.CreateBus("总线1", new SerialEndpoint("COM3"));
        var device = editor.CreateDevices(bus.Id, TestDevices.Easy302, "模块", 1)[0];
        editor.SetChannelBindings([new(mapped.Id, device.Id, 1)]);
        editor.Save();
        ChannelRuntime? runtime = null;
        var monitor = Attach(project);
        monitor.ConfigureSources(_ => null, () => runtime, () => Source(project));

        var rows = monitor.DescribeProduct(products[0])!.Channels.ToDictionary(row => row.Name);
        Assert.Equal(($"总线1 / {device.Name} / 第 1 路", "未选功能", "无运行数据"), (rows["主路"].Target, rows["主路"].Function, rows["主路"].Phase));
        Assert.Equal("未映射", rows["备用"].Target);
        Assert.Equal("无运行数据", Preview(monitor, products[0], "通道"));
        Assert.Equal("无通道", Preview(monitor, products[1], "通道"));

        await using var simulation = Simulation.Start(project.GetChannels().Select(channel => channel.Id));
        runtime = simulation;
        Assert.True(SpinWait.SpinUntil(() => Preview(monitor, products[0], "通道") == "已停止 2", TimeSpan.FromSeconds(10)));
        Assert.False(monitor.DescribeProduct(products[1])!.HasChannels);
    }

    [Fact]
    public void Selection_TogglesOnClick_AndActivationAlwaysSelectsWithinCurrentCabinet()
    {
        var project = CreateProject(new TopologyProfile(false, false, false), [2, 2]);
        var products = ProductsOf(project);
        var monitor = Attach(project);

        monitor.ToggleProductSelection(products[0]);
        monitor.ToggleProductSelection(products[0]);
        Assert.Null(monitor.SelectedProductId);
        Assert.True(monitor.TryActivateProduct(products[0]));
        Assert.True(monitor.TryActivateProduct(products[0]));
        Assert.Equal(products[0], monitor.SelectedProductId);
        Assert.False(monitor.TryActivateProduct(products[2]));

        monitor.Attach(project);
        Assert.Equal(products[0], monitor.SelectedProductId);
        monitor.SelectedCabinetIndex = 1;
        Assert.Null(monitor.SelectedProductId);
        Assert.True(monitor.TryActivateProduct(products[2]));

        monitor.Attach(CreateProject(new TopologyProfile(false, false, false), [1, 1], "另一个"));
        Assert.Null(monitor.SelectedProductId);
        Assert.Null(monitor.DescribeProduct(products[2]));
        monitor.Attach(null);
        Assert.False(monitor.HasProject);
    }

    [Fact]
    public async Task SupersededRefresh_NeverPublishesItsResult()
    {
        var project = CreateProject(new TopologyProfile(false, false, false), [1, 1]);
        var product = ProductsOf(project)[0];
        var editor = new TopologyEditor(project);
        editor.SetBarcodeCount(product, 1);
        editor.Save();
        using (var real = SqliteScanSessionStore.Create(project.DatabaseFilePath, ScanSession.Create(project.SnapshotTree(), product)))
            real.SaveBarcode(new(product, 1), "REAL", DateTimeOffset.UtcNow);
        using (var fake = SqliteScanSessionStore.Create(project.DatabaseFilePath, ScanSession.Create(project.SnapshotTree(), product), simulated: true))
            fake.SaveBarcode(new(product, 1), "SIM", DateTimeOffset.UtcNow);

        var simulated = false;
        var monitor = Attach(project);
        monitor.ConfigureSources(_ => null, () => null, () => Source(project, simulated));
        var published = 0;
        monitor.ProductDataChanged += () => published++;

        var stale = monitor.RefreshScansAsync();
        simulated = true;
        await Task.WhenAll(stale, monitor.RefreshScansAsync());
        Assert.Equal((1, "SIM　1 / 1"), (published, Preview(monitor, product, "SN")));

        // 重新挂载会取消查询并清掉旧条码。
        var cancelled = monitor.RefreshScansAsync();
        monitor.Attach(project);
        await cancelled;
        Assert.Equal((2, "读取中"), (published, Preview(monitor, product, "SN")));
    }

    private TopologyProject CreateProject(TopologyProfile profile, int[] counts, string name = "监控") =>
        TopologyProject.Create(_directory.FullName, name, new RegularTopologyPlan(profile, counts));

    private static Guid[] ProductsOf(TopologyProject project)
    {
        var tree = project.SnapshotTree();
        return [.. tree.EnumerateDepthFirst(tree.Root.Id).Where(node => node.Type == NodeType.ProductPosition).Select(node => node.Id)];
    }

    private static MonitorPageViewModel Attach(TopologyProject project)
    {
        var monitor = new MonitorPageViewModel();
        monitor.Attach(project);
        return monitor;
    }

    private static MonitorScanSource Source(TopologyProject project, bool simulated = false) =>
        MonitorScanLookup.Capture(project, simulated, null, null);

    private static string Preview(MonitorPageViewModel monitor, Guid productId, string label) =>
        monitor.DescribeProduct(productId)!.Preview.Single(field => field.Label == label).Value;
}
