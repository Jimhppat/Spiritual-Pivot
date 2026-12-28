using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Monitoring;
using SpiritualPivot.Application.Scanning;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>治具逐级嵌套，同一项目内层数可以不同。</summary>
public sealed class NestedFixtureTests : IDisposable
{
    private static readonly TopologyProfile Nested = TopologyProfile.Full with { AllowNestedFixtures = true };
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Nested.");

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void EachFixtureTakesTheNextLevelOrProducts_AndTheFifthOnlyProducts()
    {
        var tree = TopologyTree.CreateProject("规则", Nested);
        var parent = AddPath(tree, NodeType.Cabinet, NodeType.Layer, NodeType.Slot);
        NodeType[] fixtures = [NodeType.Fixture, NodeType.Fixture2, NodeType.Fixture3, NodeType.Fixture4, NodeType.Fixture5];
        for (var i = 0; i < fixtures.Length; i++)
        {
            Assert.Equal([fixtures[i], NodeType.ProductPosition], Nested.GetAllowedChildTypes(parent.Type));
            foreach (var wrong in fixtures.Where((_, level) => level != i))
                Assert.Throws<InvalidOperationException>(() => tree.AddNode(parent.Id, wrong, "越级"));
            Assert.Equal(i + 1, fixtures[i].FixtureLevel());
            parent = tree.AddNode(parent.Id, fixtures[i], "治具");
        }

        Assert.Equal([NodeType.ProductPosition], Nested.GetAllowedChildTypes(parent.Type));
        tree.AddNode(parent.Id, NodeType.ProductPosition, "产品位");
        tree.Validate();
    }

    [Fact]
    public void SiblingsMustBeTheSameKind_WhenAddingAndRestoring()
    {
        var tree = TopologyTree.CreateProject("同级", Nested);
        var slot = AddPath(tree, NodeType.Cabinet, NodeType.Layer, NodeType.Slot);
        tree.AddNode(slot.Id, NodeType.Fixture, "治具01");
        var error = Assert.Throws<InvalidOperationException>(() => tree.AddNode(slot.Id, NodeType.ProductPosition, "产品位01"));
        Assert.Contains("只能放同一种节点", error.Message);

        var stray = new TopologyNode(Guid.CreateVersion7(), "产品位01", NodeType.ProductPosition, slot.Id);
        var positions = new Dictionary<Guid, int>(tree.Positions) { [stray.Id] = 2 };
        Assert.Throws<InvalidOperationException>(() => TopologyTree.Restore([.. tree.Nodes, stray], positions, Nested));
    }

    [Fact]
    public void SingleFixtureProjects_KeepTheOriginalRule()
    {
        var tree = TopologyTree.CreateProject("单层");
        var slot = AddPath(tree, NodeType.Cabinet, NodeType.Layer, NodeType.Slot);
        Assert.Throws<InvalidOperationException>(() => tree.AddNode(slot.Id, NodeType.ProductPosition, "产品位"));
        var fixture = tree.AddNode(slot.Id, NodeType.Fixture, "治具");
        Assert.Throws<InvalidOperationException>(() => tree.AddNode(fixture.Id, NodeType.Fixture2, "二级治具"));
        Assert.Throws<ArgumentOutOfRangeException>(() => TopologyProfile.Full.PathWith(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => TopologyProfile.Full.PathWith(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => Nested.PathWith(6));

        var editor = new TopologyEditor(TopologyProject.Create(_directory.FullName, "单层", new RegularTopologyPlan(1, 1, 2, 1, 1)));
        Assert.Empty(editor.GetFixtureHolders(editor.Root.Id));
        Assert.Equal(TopologyProfile.Full.EnabledLevels, editor.GetUsedLevels());
    }

    [Fact]
    public void Plan_CountsAllHolders_AndDoesNotOverflowWhenEveryLevelIsFull()
    {
        var plan = RegularTopologyPlan.ForFixtures(Nested, 2, [2, 3, 4], holders: 5);
        Assert.Equal([NodeType.Fixture, NodeType.Fixture2, NodeType.ProductPosition], plan.Levels);
        Assert.Equal([10L, 30L, 120L], plan.Totals);
        Assert.Equal(160, plan.NodeCount);

        var full = new RegularTopologyPlan(Nested, [.. Enumerable.Repeat(128, 9)], fixtureLevels: 5);
        Assert.Equal(long.MaxValue, full.NodeCount);
        Assert.All(full.Totals, total => Assert.True(total > 0));
        Assert.False(full.FitsInMemory);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void MixedLevels_SurviveSaveAndDriveMonitorControlAndScan(bool layer, bool slot)
    {
        var project = CreateMixed(new TopologyProfile(layer, slot, true) { AllowNestedFixtures = true });
        var editor = new TopologyEditor(project);
        var all = editor.EnumerateNodes(editor.Root.Id).Where(node => node.Type != NodeType.Project).ToArray();
        editor.SetBarcodeCount(all.Select(node => node.Id), 1);
        var group = editor.CreateGroup(NodeGroupKind.Control);
        editor.AddToGroup(NodeGroupKind.Control, group.Id, editor.GetChildren(editor.Root.Id).Select(node => node.Id));
        editor.Save();

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(project.Profile, reopened.Profile);
        var tree = reopened.SnapshotTree();
        var products = all.Where(node => node.Type == NodeType.ProductPosition).Select(node => node.Id).ToArray();
        Assert.Equal(products, MonitorProjection.Build(tree).Cabinets
            .SelectMany(cabinet => cabinet.Layers).SelectMany(item => item.Products).Select(product => product.NodeId));
        var plan = new ControlPlanner(reopened).Resolve(group.Id);
        Assert.Equal(products, plan.Nodes.Where(node => node.IsLeaf).Select(node => node.NodeId));

        var scan = ScanSession.CreateForControlGroup(tree, Assert.Single(reopened.GetControlGroups()));
        Assert.Equal(all.Select(node => node.Id), scan.Nodes.Select(node => node.NodeId));
        string file;
        using (var store = SqliteScanSessionStore.Create(reopened.DatabaseFilePath, scan))
        {
            file = store.FilePath;
            new ScanSessionService(scan, store).Scan("SN-1");
        }
        var (restoredStore, restored) = SqliteScanSessionStore.Open(file);
        using (restoredStore) Assert.True(restored.HasSameScanOrder(scan));
    }

    [Fact]
    public void Rebuild_ReplacesOnlyTheSelectedScope_AndCleansEverythingAttached()
    {
        var project = TopologyProject.Create(_directory.FullName, "重建", new RegularTopologyPlan(Nested, [1, 2, 2, 1, 2]));
        var editor = new TopologyEditor(project);
        var layers = editor.GetChildren(editor.GetChildren(editor.Root.Id)[0].Id);
        var kept = editor.EnumerateNodes(layers[1].Id).Select(node => node.Id).ToArray();
        var fixture = editor.GetChildren(editor.GetChildren(layers[0].Id)[0].Id)[0];
        var product = editor.GetChildren(fixture.Id)[0];
        var attached = Attach(editor, fixture, product);

        var impact = editor.PreviewFixtureRebuild(layers[0].Id);
        Assert.Equal(new RemovalImpact(Nodes: 6, Channels: 1, Points: 1, GroupMembers: 2), impact);
        editor.RebuildFixtures(layers[0].Id, RegularTopologyPlan.ForFixtures(Nested, 3, [1, 2, 1, 4], holders: 2));
        editor.Save();

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        var tree = reopened.SnapshotTree();
        Assert.Equal(kept, tree.EnumerateDepthFirst(layers[1].Id).Select(node => node.Id));
        Assert.Equal(16, tree.EnumerateDepthFirst(layers[0].Id).Count(node => node.Type == NodeType.ProductPosition));
        Assert.Equal("二级治具02", tree.GetChildren(tree.GetChildren(tree.GetChildren(layers[0].Id)[1].Id)[0].Id)[1].Name);
        Assert.Empty(reopened.GetChannels());
        Assert.Empty(reopened.GetChannelBindings());
        Assert.All(reopened.GetControlGroups().Concat(reopened.GetTemperatureZones()), item => Assert.Empty(item.MemberIds));
        var point = Assert.Single(reopened.GetPoints());
        Assert.Equal(attached.PointId, point.PointId);
        Assert.Null(point.Owner);
    }

    [Fact]
    public void Rebuild_CanBeDiscarded_AndRejectsUnsuitablePlansWithoutChanges()
    {
        var project = TopologyProject.Create(_directory.FullName, "放弃", new RegularTopologyPlan(Nested, [1, 1, 2, 1, 1]));
        var editor = new TopologyEditor(project);
        var before = editor.EnumerateNodes(editor.Root.Id).Select(node => node.Id).ToArray();
        var fixture = editor.EnumerateNodes(editor.Root.Id).First(node => node.Type == NodeType.Fixture);
        var plan = RegularTopologyPlan.ForFixtures(Nested, 0, [3], holders: 2);
        Assert.Throws<InvalidOperationException>(() => editor.RebuildFixtures(fixture.Id, plan));
        Assert.Throws<InvalidOperationException>(() =>
            editor.RebuildFixtures(editor.Root.Id, new RegularTopologyPlan(Nested, [1, 1, 1, 1], fixtureLevels: 0)));
        Assert.Throws<InvalidOperationException>(() => editor.RebuildFixtures(editor.Root.Id,
            RegularTopologyPlan.ForFixtures(Nested with { EnableLayer = false }, 0, [3], holders: 2)));
        Assert.False(editor.HasChanges);
        Assert.Equal(before, editor.EnumerateNodes(editor.Root.Id).Select(node => node.Id));

        editor.RebuildFixtures(editor.Root.Id, plan);
        Assert.True(editor.HasChanges);
        Assert.Equal(before, new TopologyEditor(project).EnumerateNodes(editor.Root.Id).Select(node => node.Id));
    }

    [Fact]
    public void ChildCount_KeepsTheExistingKind_AndChangesKindOnlyWhenEmpty()
    {
        var editor = new TopologyEditor(TopologyProject.Create(
            _directory.FullName, "逐个调整", new RegularTopologyPlan(Nested, [1, 1, 1, 1, 2])));
        var slot = editor.EnumerateNodes(editor.Root.Id).Single(node => node.Type == NodeType.Slot);
        Assert.Throws<InvalidOperationException>(() => editor.SetChildCount(slot.Id, 2, NodeType.ProductPosition));
        Assert.Throws<ArgumentException>(() => editor.SetChildCount(slot.Id, 2, NodeType.Fixture2));
        editor.SetChildCount(slot.Id, 2);
        Assert.All(editor.GetChildren(slot.Id), node => Assert.Equal(NodeType.Fixture, node.Type));

        var fixture = editor.GetChildren(slot.Id)[1];
        editor.SetChildCount(fixture.Id, 3, NodeType.Fixture2);
        Assert.Equal(["二级治具01", "二级治具02", "二级治具03"], editor.GetChildren(fixture.Id).Select(node => node.Name));
        editor.SetChildCount(slot.Id, 0);
        editor.SetChildCount(slot.Id, 1, NodeType.ProductPosition);
        editor.SetChildCount(slot.Id, 4);
        Assert.All(editor.GetChildren(slot.Id), node => Assert.Equal(NodeType.ProductPosition, node.Type));
    }

    [Fact]
    public void BarcodeDefaults_AreSavedPerLevel_AndAppliedWhenRebuilding()
    {
        var project = TopologyProject.Create(_directory.FullName, "条码", new RegularTopologyPlan(Nested, [1, 1, 1, 1, 1]));
        var editor = new TopologyEditor(project);
        Assert.DoesNotContain(NodeType.Fixture2, editor.GetUsedLevels());
        var defaults = new BarcodeDefaultProfile(1, 2, 3, 4, 5) { Fixture2Count = 6, Fixture3Count = 7, Fixture5Count = 9 };
        editor.SetBarcodeDefaults(defaults);
        editor.RebuildFixtures(editor.Root.Id, RegularTopologyPlan.ForFixtures(Nested, 3, [1, 1, 1, 1], holders: 1));
        Assert.Equal(Nested.PathWith(3), editor.GetUsedLevels());
        editor.Save();

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(defaults, reopened.GetBarcodeDefaults());
        Assert.Equal([4, 6, 7, 5], reopened.SnapshotTree().EnumerateDepthFirst(reopened.Root.Id)
            .Where(node => node.Type.FixtureLevel() > 0 || node.Type == NodeType.ProductPosition).Select(node => node.BarcodeCount));
    }

    [Fact]
    public void ProjectFormat_IsRaisedOnlyForNestedFixtures()
    {
        var single = TopologyProject.Create(_directory.FullName, "单层格式", new RegularTopologyPlan(1, 1, 1, 1, 1));
        var nested = TopologyProject.Create(_directory.FullName, "多层格式", new RegularTopologyPlan(Nested, [1, 1, 1, 1, 1]));
        Assert.Equal(1, Query(single, "PRAGMA user_version;"));
        Assert.Equal(2, Query(nested, "PRAGMA user_version;"));
        Assert.Equal(0, Query(single, "SELECT COUNT(*) FROM sqlite_master WHERE name='NestedFixtureDefaults';"));

        var editor = new TopologyEditor(single);
        editor.SetBarcodeDefaults(BarcodeDefaultProfile.Empty with { Fixture2Count = 1 });
        Assert.Throws<InvalidOperationException>(editor.Save);
        Assert.Equal(BarcodeDefaultProfile.Empty, TopologyProject.Open(single.DatabaseFilePath).GetBarcodeDefaults());
    }

    [Theory]
    [InlineData("DROP TABLE NestedFixtureDefaults;")]
    [InlineData("UPDATE ProjectTopology SET EnableFixture=0;")]
    public void ProjectFormat_RejectsDamagedNestedConfiguration(string change)
    {
        var project = TopologyProject.CreateEmpty(_directory.FullName, "损坏", Nested);
        Query(project, change);
        Assert.False(TopologyProject.TryOpen(project.DatabaseFilePath, out _, out var reason));
        Assert.Contains("拓扑配置", reason);
    }

    // 各节点依次套 0 到 5 层治具。
    private TopologyProject CreateMixed(TopologyProfile profile)
    {
        var levels = profile.PathWith(0).Count;
        var project = TopologyProject.Create(_directory.FullName, "混用",
            new RegularTopologyPlan(profile, [.. Enumerable.Repeat(6, levels - 1), 1], fixtureLevels: 0));
        var editor = new TopologyEditor(project);
        var holders = editor.GetFixtureHolders(editor.Root.Id);
        for (var i = 0; i < Math.Min(holders.Count, 12); i++)
            editor.RebuildFixtures(holders[i].Id, RegularTopologyPlan.ForFixtures(profile, i % 6, [.. Enumerable.Repeat(2, i % 6 + 1)], 1));
        editor.Save();
        Assert.Equal(profile.EnabledLevels, new TopologyEditor(project).GetUsedLevels());
        return project;
    }

    private static PlcPoint Attach(TopologyEditor editor, TopologyNode fixture, TopologyNode product)
    {
        var model = new DeviceModel("source", "源载", "双向源载", 127, LineCount: 4) { Modes = [FunctionMode.LoadConstantCurrent] };
        var bus = editor.CreateBus("总线", new SerialEndpoint("COM3"));
        var device = editor.CreateDevices(bus.Id, model, "源载")[0];
        var channel = editor.CreateChannel(product.Id);
        editor.SetChannelFunctions(new Dictionary<Guid, ChannelFunction> { [channel.Id] = ChannelFunction.Load }, _ => model);
        editor.SetChannelBindings([new ChannelBinding(channel.Id, device.Id, 1)]);
        editor.AddToGroup(NodeGroupKind.Control, editor.CreateGroup(NodeGroupKind.Control).Id, [fixture.Id]);
        editor.AddToGroup(NodeGroupKind.TemperatureZone, editor.CreateGroup(NodeGroupKind.TemperatureZone).Id, [product.Id]);

        var plc = editor.CreateDevices(bus.Id, TestDevices.Smart, "PLC", 2)[0];
        var row = new PointRow(2, "VW100", "电源", PointTable.TextOf(PointType.Int16), PointTable.ReadWrite, "", "", "", null);
        editor.AddPoint(PointTable.ParseOne(plc.Id, row, [TestDevices.Vw]));
        return editor.SetPointOwner(editor.GetPoints(plc.Id)[0], new PointOwner(PointOwnerKind.Physical, fixture.Id));
    }

    private static TopologyNode AddPath(TopologyTree tree, params NodeType[] types) =>
        types.Aggregate(tree.Root, (parent, type) => tree.AddNode(parent.Id, type, NodeTypes.LabelOf(type)));

    private static long Query(TopologyProject project, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={project.DatabaseFilePath};Pooling=False");
        return connection.ExecuteScalar<long>(sql);
    }
}
