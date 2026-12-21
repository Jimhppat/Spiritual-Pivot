using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class ControlGroupTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "SpiritualPivot.ControlGroupTests",
        Guid.NewGuid().ToString("N"));

    public ControlGroupTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void CreateControlGroup_UsesFirstFreeDefaultName_AndRejectsDuplicateNames()
    {
        var (_, editor, _) = CreateProject("分组命名");

        var first = editor.CreateControlGroup();
        var second = editor.CreateControlGroup();
        Assert.Equal("控制组01", first.Name);
        Assert.Equal("控制组02", second.Name);
        Assert.True(editor.HasChanges);

        editor.DeleteControlGroup(first.Id);
        Assert.Equal("控制组01", editor.CreateControlGroup().Name);

        Assert.Throws<InvalidOperationException>(() => editor.RenameControlGroup(second.Id, " 控制组01 "));
        Assert.Throws<ArgumentException>(() => editor.CreateControlGroup("  "));
        editor.RenameControlGroup(second.Id, " 备用组 ");
        Assert.Equal("备用组", editor.ControlGroups.Single(group => group.Id == second.Id).Name);
    }

    [Fact]
    public void AddToControlGroup_PacksWholeSubtree()
    {
        var (_, editor, cabinets) = CreateProject("整棵子树");
        var group = editor.CreateControlGroup();

        Assert.Equal(1, editor.AddToControlGroup(group.Id, [cabinets[0].Id]));

        var subtree = editor.EnumerateNodes(cabinets[0].Id).Select(static node => node.Id).ToArray();
        Assert.Equal(subtree, editor.GetControlGroupNodes(group.Id).Select(static node => node.Id));
        Assert.All(subtree, id => Assert.Equal(group.Id, editor.FindControlGroup(id)?.Id));
        Assert.Null(editor.FindControlGroup(cabinets[1].Id));
        Assert.Null(editor.FindControlGroup(editor.Root.Id));
        Assert.Equal(cabinets[0].Id, Assert.Single(Assert.Single(editor.ControlGroups).MemberIds));
    }

    [Fact]
    public void AddToControlGroup_NodeCoveredByOtherGroup_RejectsWholeBatch()
    {
        var (_, editor, cabinets) = CreateProject("分组冲突");
        var groupA = editor.CreateControlGroup();
        var groupB = editor.CreateControlGroup();
        editor.AddToControlGroup(groupA.Id, [cabinets[0].Id]);
        var layer = editor.GetChildren(cabinets[0].Id)[0];
        var before = editor.ControlGroups;

        var error = Assert.Throws<InvalidOperationException>(() =>
            editor.AddToControlGroup(groupB.Id, [cabinets[1].Id, layer.Id]));

        Assert.Contains("柜体01/层01", error.Message);
        Assert.Equal(before, editor.ControlGroups);
        Assert.Equal(0, editor.AddToControlGroup(groupA.Id, [layer.Id]));
    }

    [Fact]
    public void AddToControlGroup_MovesNodeAndAbsorbedMembersIntoTargetGroup()
    {
        var (_, editor, cabinets) = CreateProject("移入分组");
        var groupA = editor.CreateControlGroup();
        var groupB = editor.CreateControlGroup();
        var layer = editor.GetChildren(cabinets[0].Id)[1];
        editor.AddToControlGroup(groupB.Id, [layer.Id, cabinets[1].Id]);

        Assert.Equal(2, editor.AddToControlGroup(groupA.Id, [cabinets[0].Id, cabinets[1].Id]));

        var groups = editor.ControlGroups;
        Assert.Empty(groups.Single(group => group.Id == groupB.Id).MemberIds);
        Assert.Equal(
            new[] { cabinets[0].Id, cabinets[1].Id }.Order(),
            groups.Single(group => group.Id == groupA.Id).MemberIds);
        Assert.Equal(groupA.Id, editor.FindControlGroup(layer.Id)?.Id);
    }

    [Fact]
    public void AddToControlGroup_RejectsProjectRootAndUnknownTargets()
    {
        var (_, editor, cabinets) = CreateProject("非法目标");
        var group = editor.CreateControlGroup();

        Assert.Throws<ArgumentException>(() => editor.AddToControlGroup(group.Id, [editor.Root.Id]));
        Assert.Throws<KeyNotFoundException>(() => editor.AddToControlGroup(Guid.CreateVersion7(), [cabinets[0].Id]));
        Assert.Throws<KeyNotFoundException>(() => editor.AddToControlGroup(group.Id, [Guid.CreateVersion7()]));
        Assert.Empty(Assert.Single(editor.ControlGroups).MemberIds);
    }

    [Fact]
    public void RemoveFromControlGroup_OnlyDirectMembersCanBeRemoved()
    {
        var (_, editor, cabinets) = CreateProject("移出分组");
        var group = editor.CreateControlGroup();
        editor.AddToControlGroup(group.Id, [cabinets[0].Id]);
        var layer = editor.GetChildren(cabinets[0].Id)[0];

        Assert.Throws<InvalidOperationException>(() => editor.RemoveFromControlGroup([layer.Id]));
        Assert.Equal(0, editor.RemoveFromControlGroup([cabinets[1].Id]));
        Assert.Equal(1, editor.RemoveFromControlGroup([layer.Id, cabinets[0].Id]));
        Assert.Null(editor.FindControlGroup(layer.Id));

        editor.AddToControlGroup(group.Id, [cabinets[1].Id]);
        editor.DeleteControlGroup(group.Id);
        Assert.Empty(editor.ControlGroups);
        Assert.Null(editor.FindControlGroup(cabinets[1].Id));
    }

    [Fact]
    public void SetChildCount_RemovingGroupedNodes_PrunesMembersButKeepsGroup()
    {
        var (project, editor, cabinets) = CreateProject("缩减拓扑");
        var group = editor.CreateControlGroup();
        editor.AddToControlGroup(group.Id, [cabinets[1].Id]);

        editor.SetChildCount(editor.Root.Id, 1);

        Assert.Empty(Assert.Single(editor.ControlGroups).MemberIds);
        editor.Save();
        Assert.Empty(Assert.Single(TopologyProject.Open(project.DatabaseFilePath).GetControlGroups()).MemberIds);
    }

    [Fact]
    public void ControlGroups_SaveAndReopen_RoundTrip()
    {
        var (project, editor, cabinets) = CreateProject("分组保存");
        var layers = editor.GetChildren(cabinets[1].Id);
        var groupA = editor.CreateControlGroup();
        var groupB = editor.CreateControlGroup("备用组");
        editor.AddToControlGroup(groupA.Id, [cabinets[0].Id, layers[0].Id]);
        editor.AddToControlGroup(groupB.Id, [layers[1].Id]);
        var expected = editor.ControlGroups;
        editor.Save();

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(expected, reopened.GetControlGroups());

        var reopenedEditor = new TopologyEditor(reopened);
        Assert.Equal(groupB.Id, reopenedEditor.FindControlGroup(layers[1].Id)?.Id);
        Assert.Equal(groupA.Id, reopenedEditor.FindControlGroup(reopenedEditor.GetChildren(cabinets[0].Id)[0].Id)?.Id);
    }

    [Fact]
    public void OldProjectWithoutControlGroupTables_OpensEmpty_AndSaveCreatesTables()
    {
        var (project, _, cabinets) = CreateProject("旧项目");
        using (var connection = OpenRawConnection(project.DatabaseFilePath))
        {
            connection.Execute("DROP TABLE ControlGroupMembers; DROP TABLE ControlGroups;");
        }

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Empty(reopened.GetControlGroups());

        var editor = new TopologyEditor(reopened);
        var group = editor.CreateControlGroup();
        editor.AddToControlGroup(group.Id, [cabinets[0].Id]);
        editor.Save();

        Assert.Equal(editor.ControlGroups, TopologyProject.Open(project.DatabaseFilePath).GetControlGroups());
    }

    [Fact]
    public void RemoveNode_DropsGroupMembershipInMemoryAndOnDisk()
    {
        var (project, editor, cabinets) = CreateProject("删除节点");
        var group = editor.CreateControlGroup();
        editor.AddToControlGroup(group.Id, [cabinets[1].Id]);
        editor.Save();

        project.RemoveNode(cabinets[1].Id);

        Assert.Empty(Assert.Single(project.GetControlGroups()).MemberIds);
        // 下一次写入会核对磁盘上的控制组，内存与数据库不一致时会被拒绝。
        project.RenameNode(cabinets[0].Id, "柜体A");
        Assert.Empty(Assert.Single(TopologyProject.Open(project.DatabaseFilePath).GetControlGroups()).MemberIds);
    }

    [Fact]
    public void Write_WhenControlGroupsChangedExternally_IsRejectedAsStale()
    {
        var (project, editor, cabinets) = CreateProject("外部修改");
        editor.CreateControlGroup();
        editor.Save();

        using (var connection = OpenRawConnection(project.DatabaseFilePath))
        {
            connection.Execute("UPDATE ControlGroups SET Name = '外部组';");
        }

        Assert.Throws<InvalidOperationException>(() => project.RenameNode(cabinets[0].Id, "柜体A"));
    }

    [Fact]
    public void Database_RejectsSecondDirectGroup_AndOpenRejectsOverlappingMembers()
    {
        var (project, editor, cabinets) = CreateProject("重叠数据");
        var groupA = editor.CreateControlGroup();
        var groupB = editor.CreateControlGroup();
        editor.AddToControlGroup(groupA.Id, [cabinets[0].Id]);
        var layerId = editor.GetChildren(cabinets[0].Id)[0].Id;
        editor.Save();

        using (var connection = OpenRawConnection(project.DatabaseFilePath))
        {
            const string insertMember = "INSERT INTO ControlGroupMembers (NodeId, GroupId) VALUES (@NodeId, @GroupId);";
            Assert.Throws<SqliteException>(() => connection.Execute(
                insertMember,
                new { NodeId = cabinets[0].Id.ToString("D"), GroupId = groupB.Id.ToString("D") }));
            connection.Execute(
                insertMember,
                new { NodeId = layerId.ToString("D"), GroupId = groupB.Id.ToString("D") });
        }

        Assert.False(TopologyProject.TryOpen(project.DatabaseFilePath, out _, out var error));
        Assert.Contains("控制组", error);
    }

    // 两个柜体、每个柜体两层，保存后返回一个干净的编辑会话。
    private (TopologyProject Project, TopologyEditor Editor, IReadOnlyList<TopologyNode> Cabinets) CreateProject(string name)
    {
        var project = TopologyProject.Create(_tempRoot, name);
        var setup = new TopologyEditor(project);
        setup.SetChildCount(setup.Root.Id, 2);
        foreach (var cabinet in setup.GetChildren(setup.Root.Id))
        {
            setup.SetChildCount(cabinet.Id, 2);
        }

        setup.Save();

        var editor = new TopologyEditor(project);
        return (project, editor, editor.GetChildren(editor.Root.Id));
    }

    private static SqliteConnection OpenRawConnection(string databaseFilePath)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databaseFilePath,
            Pooling = false
        }.ConnectionString);
        connection.Open();
        return connection;
    }
}
