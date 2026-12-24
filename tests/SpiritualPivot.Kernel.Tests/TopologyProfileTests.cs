using SpiritualPivot.Application.Monitoring;
using SpiritualPivot.Application.Scanning;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class TopologyProfileTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SpiritualPivot.ProfileTests.");

    public void Dispose() => _directory.Delete(recursive: true);

    public static TheoryData<bool, bool, bool> Profiles => new()
    {
        { false, false, false }, { false, false, true }, { false, true, false }, { false, true, true },
        { true, false, false }, { true, false, true }, { true, true, false }, { true, true, true }
    };

    [Theory]
    [MemberData(nameof(Profiles))]
    public void Profile_OnlyAdjacentEnabledTypesAreAllowedAcrossEditCloneAndRestore(bool layer, bool slot, bool fixture)
    {
        var profile = new TopologyProfile(layer, slot, fixture);
        var expected = new List<NodeType> { NodeType.Project, NodeType.Cabinet };
        if (layer) expected.Add(NodeType.Layer);
        if (slot) expected.Add(NodeType.Slot);
        if (fixture) expected.Add(NodeType.Fixture);
        expected.Add(NodeType.ProductPosition);
        Assert.Equal(expected.Skip(1), profile.EnabledLevels);

        foreach (var parent in Enum.GetValues<NodeType>())
        {
            var index = expected.IndexOf(parent);
            NodeType? next = index >= 0 && index + 1 < expected.Count ? expected[index + 1] : null;
            Assert.Equal(next, profile.GetAllowedChildType(parent));
            foreach (var child in Enum.GetValues<NodeType>())
                Assert.Equal(next == child, profile.CanHaveChildType(parent, child));
        }

        var tree = TopologyTree.CreateProject("手动", profile);
        var current = tree.Root;
        foreach (var type in expected.Skip(1))
        {
            foreach (var wrong in Enum.GetValues<NodeType>().Where(t => t != type))
                Assert.Throws<InvalidOperationException>(() => tree.AddNode(current.Id, wrong, "非法"));
            current = tree.AddNode(current.Id, type, type.ToString());
        }
        Assert.Throws<InvalidOperationException>(() => tree.AddNode(current.Id, NodeType.ProductPosition, "重复"));
        tree.Validate();
        var clone = tree.Clone();
        Assert.Equal(profile, clone.Profile);
        Assert.Equal(expected, clone.EnumerateDepthFirst(clone.Root.Id).Select(n => n.Type));
        var conflicting = profile with { EnableSlot = !slot };
        Assert.Throws<InvalidOperationException>(() => TopologyTree.Restore(tree.Nodes, tree.Positions, conflicting));
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void CreateClearReopenAndRegenerate_RetainsProfileAndUsesActualParent(bool layer, bool slot, bool fixture)
    {
        var profile = new TopologyProfile(layer, slot, fixture);
        var counts = new List<int> { 2 };
        if (layer) counts.Add(3);
        if (slot) counts.Add(4);
        if (fixture) counts.Add(2);
        counts.Add(5);
        var plan = new RegularTopologyPlan(profile, counts);
        var expectedProducts = 2 * (layer ? 3 : 1) * (slot ? 4 : 1) * (fixture ? 2 : 1) * 5;
        Assert.Equal(expectedProducts, plan.Totals[^1]);
        var project = TopologyProject.Create(_directory.FullName, "创建与重建", plan);
        var originalRoot = project.Root.Id;
        project.Reload();
        Assert.Equal(profile, project.Profile);
        Assert.Equal(plan.NodeCount, project.Positions.Count);
        Assert.Equal(expectedProducts, project.Nodes.Count(n => n.Type == NodeType.ProductPosition));

        var clear = new TopologyEditor(project);
        Assert.Equal(plan.NodeCount, clear.SetChildCount(originalRoot, 0).Count);
        clear.Save();
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(profile, reopened.Profile);
        Assert.Equal(1, reopened.NodeCount);
        var editor = new TopologyEditor(reopened);
        var mismatch = profile with { EnableFixture = !fixture };
        var wrongPlan = new RegularTopologyPlan(mismatch, mismatch.EnabledLevels.Select(_ => 1).ToArray());
        Assert.Throws<InvalidOperationException>(() => editor.GenerateRegularTopology(wrongPlan));
        Assert.False(editor.HasChanges);
        var defaults = new BarcodeDefaultProfile(1, 2, 3, 4, 5);
        editor.SetBarcodeDefaults(defaults);
        editor.GenerateRegularTopology(plan);
        editor.Save();
        reopened.Reload();
        Assert.Equal(originalRoot, reopened.Root.Id);
        Assert.Equal(profile, reopened.Profile);
        Assert.Equal(plan.NodeCount + 1, reopened.NodeCount);
        for (var i = 0; i < plan.Levels.Count; i++)
            Assert.Equal(plan.Totals[i], reopened.Nodes.Count(n => n.Type == plan.Levels[i]));
        Assert.All(reopened.Nodes, n => Assert.Equal(defaults.Get(n.Type), n.BarcodeCount));

        var cabinet = reopened.GetChildren(originalRoot)[0];
        var manual = new TopologyEditor(reopened);
        manual.SetChildCount(cabinet.Id, 0);
        manual.SetChildCount(cabinet.Id, 1);
        var added = Assert.Single(manual.GetChildren(cabinet.Id));
        Assert.Equal(plan.Levels[1], added.Type);
        Assert.Equal(defaults.Get(added.Type), added.BarcodeCount);
        manual.Save();
        var direct = reopened.AddNode(cabinet.Id, plan.Levels[1], "手动新增");
        Assert.Equal(2, reopened.GetPosition(direct.Id));
        Assert.Equal(profile, TopologyProject.Open(reopened.DatabaseFilePath).Profile);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void MonitoringAndScans_UseTheSamePhysicalOrderAndRealPaths(bool layer, bool slot, bool fixture)
    {
        var profile = new TopologyProfile(layer, slot, fixture);
        var plan = new RegularTopologyPlan(profile, profile.EnabledLevels.Select(_ => 2).ToArray());
        var project = TopologyProject.Create(_directory.FullName, "监控与续扫", plan);
        var editor = new TopologyEditor(project);
        var cabinets = editor.GetChildren(editor.Root.Id);
        var group = editor.CreateGroup(NodeGroupKind.Control);
        editor.AddToGroup(NodeGroupKind.Control, group.Id, cabinets.Reverse().Select(n => n.Id));
        var products = editor.EnumerateNodes(editor.Root.Id).Where(n => n.Type == NodeType.ProductPosition).ToArray();
        editor.SetBarcodeCount(products.Select(n => n.Id), 2);
        editor.Save();

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        var tree = reopened.SnapshotTree();
        var monitor = MonitorProjection.Build(tree);
        Assert.Equal(2, monitor.Cabinets.Count);
        Assert.All(monitor.Cabinets, cabinet =>
        {
            Assert.Equal(layer, cabinet.ShowLayerNumbers);
            Assert.Equal(layer ? 2 : 1, cabinet.Layers.Count);
            if (!layer) Assert.Equal(cabinet.CabinetId, cabinet.Layers[0].LayerId);
        });
        var displayed = monitor.Cabinets.SelectMany(c => c.Layers).SelectMany(l => l.Products).Select(p => p.NodeId);
        Assert.Equal(products.Select(n => n.Id), displayed);
        var session = ScanSession.Create(tree, tree.Root.Id);
        var savedGroup = Assert.Single(reopened.GetControlGroups());
        Assert.Equal(tree.NodeCount - 1, savedGroup.GetNodes(tree).Count);
        var groupScan = ScanSession.CreateForControlGroup(tree, savedGroup);
        Assert.True(session.HasSameScanOrder(groupScan));
        Assert.Equal(products.Length * 2, session.ExpectedTotal);
        Assert.Equal(products.Select(n => n.Id), session.Nodes.Select(n => n.NodeId));
        var expectedPath = "柜体01" + (layer ? " / 层01" : "") + (slot ? " / 槽位01" : "") +
                           (fixture ? " / 治具01" : "") + " / 产品位01";
        Assert.Equal(expectedPath, groupScan.Nodes[0].Path);

        string file;
        using (var store = SqliteScanSessionStore.Create(reopened.DatabaseFilePath, groupScan))
        {
            file = store.FilePath;
            new ScanSessionService(groupScan, store).Scan("SN-1");
        }
        var (restoredStore, restored) = SqliteScanSessionStore.Open(file);
        using (restoredStore)
        {
            Assert.True(restored.HasSameScanOrder(groupScan));
            Assert.Equal(expectedPath, restored.Nodes[0].Path);
            Assert.Equal(new ScanSlot(products[0].Id, 2), restored.Cursor);
        }
    }

    [Fact]
    public void NoLayer_UsesWholeWidthAndPreservesPhysicalOrderAfterGapReuse()
    {
        var tree = TopologyTree.CreateProject("无层", new(false, false, false));
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体");
        var first = tree.AddNode(cabinet.Id, NodeType.ProductPosition, "产品位1");
        var second = tree.AddNode(cabinet.Id, NodeType.ProductPosition, "产品位2");
        tree.RemoveNode(first.Id);
        var replacement = tree.AddNode(cabinet.Id, NodeType.ProductPosition, "新产品位");
        var section = Assert.Single(Assert.Single(MonitorProjection.Build(tree).Cabinets).Layers);
        Assert.Equal([replacement.Id, second.Id], section.Products.Select(p => p.NodeId));
        var flat = MonitorLayoutCalculator.Calculate([2], 800, 640, showLayerNumbers: false);
        Assert.Equal(MonitorLayoutCalculator.Calculate([2], 800 + MonitorLayoutCalculator.IndexColumnWidth, 640), flat);
    }

    [Fact]
    public void Plan_RejectsMissingExtraOrZeroCountsAndCopiesInput()
    {
        var profile = new TopologyProfile(false, false, false);
        Assert.Throws<ArgumentException>(() => new RegularTopologyPlan(profile, [1]));
        Assert.Throws<ArgumentException>(() => new RegularTopologyPlan(profile, [1, 2, 3]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegularTopologyPlan(profile, [1, 0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegularTopologyPlan(profile, [1, 129]));
        int[] counts = [1, 128];
        var plan = new RegularTopologyPlan(profile, counts);
        counts[1] = 0;
        Assert.Equal(128, plan.Counts[1]);
        Assert.Equal(129, plan.NodeCount);
    }
}
