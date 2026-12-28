using Dapper;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class LogicalTreeTests
{
    private const NodeGroupKind Control = NodeGroupKind.Control;
    private const NodeGroupKind Zone = NodeGroupKind.TemperatureZone;

    [Fact]
    public void BothTrees_RoundTrip_AndParentScanFollowsPhysicalOrder()
    {
        using var spec = new OfflineControlProject();
        var editor = new TopologyEditor(spec.Project);
        editor.SetBarcodeCount(spec.Layers, 1);
        var root = editor.CreateGroup(Control, "全柜");
        var branch = editor.CreateChildGroup(Control, root.Id, "一班");
        var last = editor.CreateChildGroup(Control, root.Id, "二班");
        editor.MoveGroup(Control, spec.Group, branch.Id);
        editor.AddToGroup(Control, last.Id, spec.Layers[3..]);
        var zone = editor.CreateGroup(Zone, "高温");
        var child = editor.CreateChildGroup(Zone, zone.Id, "区段");
        editor.AddToGroup(Zone, child.Id, [spec.Cabinet]);
        Assert.Equal(spec.Layers, editor.GetGroupNodes(Control, root.Id).Select(node => node.Id));
        Assert.Equal(7, editor.GetGroupNodes(Zone, zone.Id).Count);
        editor.Save();

        var project = spec.Reopen();
        var physical = project.SnapshotTree();
        var tree = new LogicalTree(physical, Control, project.GetControlGroups());
        Assert.Equal([0, 1, 2, 1], tree.Ordered.Select(item => item.Depth));
        Assert.Equal("全柜 / 一班 / A", tree.PathOf(spec.Group));
        Assert.Empty(tree.Ordered[0].Group.MemberIds);
        Assert.Equal(zone.Id, project.GetTemperatureZones().Single(item => item.Id == child.Id).ParentId);
        var scan = ScanSession.CreateForControlGroup(physical, tree.Resolve(root.Id));
        Assert.Equal(root.Id, scan.ControlGroupId);
        Assert.Equal(spec.Layers, scan.Nodes.Select(node => node.NodeId));
        Assert.Equal(spec.Layers[..3], ScanSession.CreateForControlGroup(physical, project.GetControlGroups()
            .Single(group => group.Id == spec.Group)).Nodes.Select(node => node.NodeId));
    }

    [Fact]
    public void InvalidMovesAndBranchEdits_LeaveDraftIntact()
    {
        using var spec = new OfflineControlProject();
        var editor = new TopologyEditor(spec.Project);
        var root = editor.CreateGroup(Control);
        var child = editor.CreateChildGroup(Control, root.Id);
        var zone = editor.CreateGroup(Zone);
        editor.MoveGroup(Control, spec.Group, child.Id);
        var before = editor.GetGroups(Control);
        Assert.Throws<InvalidOperationException>(() => editor.MoveGroup(Control, root.Id, child.Id));
        Assert.Throws<InvalidOperationException>(() => editor.MoveGroup(Control, child.Id, child.Id));
        Assert.Throws<InvalidOperationException>(() => editor.MoveGroup(Control, root.Id, zone.Id));
        Assert.Throws<InvalidOperationException>(() => editor.MoveGroup(Control, root.Id, Guid.CreateVersion7()));
        Assert.Throws<InvalidOperationException>(() => editor.CreateChildGroup(Control, spec.Group));
        Assert.Throws<InvalidOperationException>(() => editor.AddToGroup(Control, root.Id, [spec.Layers[5]]));
        Assert.Throws<InvalidOperationException>(() => editor.DeleteGroup(Control, child.Id));
        Assert.Equal(before, editor.GetGroups(Control));
        editor.MoveGroup(Control, spec.Group, null);
        editor.DeleteGroup(Control, child.Id);
        editor.AddToGroup(Control, root.Id, [spec.Layers[5]]);
        Assert.Single(editor.GetGroupNodes(Control, root.Id));
    }

    [Fact]
    public void LogicalDepth_IsIndependentOfEnabledPhysicalLevels()
    {
        var tree = TopologyTree.CreateProject("两层", new(false, false, false));
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜");
        var position = tree.AddNode(cabinet.Id, NodeType.ProductPosition, "工位");
        var groups = new List<NodeGroup>();
        for (var index = 0; index < 12; index++)
            groups.Add(new(Control, Guid.CreateVersion7(), $"级{index}", index == 11 ? [position.Id] : [], groups.LastOrDefault()?.Id));
        var logical = new LogicalTree(tree, Control, groups);
        Assert.Equal(11, logical.Ordered[^1].Depth);
        Assert.Equal(position.Id, Assert.Single(logical.Resolve(groups[0].Id).MemberIds));
    }

    [Fact]
    public void FlatDatabase_OnlyGetsParentColumnOnSave_AndExternalMoveIsDetected()
    {
        using var spec = new OfflineControlProject();
        using var db = spec.Connect();
        db.Execute("ALTER TABLE ControlGroups DROP COLUMN ParentId;");
        var legacy = spec.Reopen();
        Assert.Null(Assert.Single(legacy.GetControlGroups()).ParentId);
        const string count = "SELECT count(*) FROM pragma_table_info('ControlGroups') WHERE name = 'ParentId';";
        Assert.Equal(0, db.ExecuteScalar<int>(count));
        var editor = new TopologyEditor(legacy);
        var root = editor.CreateGroup(Control);
        editor.MoveGroup(Control, spec.Group, root.Id);
        editor.Save();
        Assert.Equal(1, db.ExecuteScalar<int>(count));
        var next = new TopologyEditor(spec.Reopen());
        next.RenameGroup(Control, root.Id, "新名字");
        db.Execute("UPDATE ControlGroups SET ParentId = NULL;");
        Assert.Throws<InvalidOperationException>(next.Save);
        db.Execute("UPDATE ControlGroups SET ParentId = Id WHERE Id = @Id;", new { root.Id });
        Assert.False(TopologyProject.TryOpen(legacy.DatabaseFilePath, out _, out var error));
        Assert.Contains("循环", error);
    }
}
