using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class ChannelTwinTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Channels.").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void AllPhysicalLevels_SupportIndependentChannels_AndReopenWithStableIds()
    {
        var project = TopologyProject.Create(_directory, "全层级");
        var editor = new TopologyEditor(project);
        Assert.Throws<ArgumentException>(() => editor.CreateChannel(editor.Root.Id));
        Assert.Throws<KeyNotFoundException>(() => editor.CreateChannel(Guid.CreateVersion7()));
        Assert.False(editor.HasChanges);

        editor.GenerateRegularTopology(new RegularTopologyPlan(1, 1, 1, 1, 1));
        var nodes = editor.EnumerateNodes(editor.Root.Id).Skip(1).ToArray();
        Assert.Equal(5, nodes.Length);
        var expected = new List<ChannelTwin>();
        foreach (var node in nodes)
        {
            Assert.Empty(editor.GetChannels(node.Id));
            var channel = editor.CreateChannel(node.Id);
            Assert.Equal("通道01", channel.Name);
            Assert.Equal(node.Id, channel.NodeId);
            Assert.NotEqual(node.Id, channel.Id);
            Assert.Equal(7, channel.Id.Version);
            expected.Add(channel);
        }
        Assert.Equal(expected.Count, expected.Select(c => c.Id).Distinct().Count());
        Assert.Empty(project.GetChannels());
        editor.Save();
        Assert.Throws<InvalidOperationException>(() => editor.CreateChannel(nodes[0].Id));
        Assert.Equal(expected, TopologyProject.Open(project.DatabaseFilePath).GetChannels());
    }

    [Fact]
    public void ProductPositionsBelowACount_AreLimitedToScope_AndSkipFullOnes()
    {
        var project = TopologyProject.Create(_directory, "批量新增");
        var editor = new TopologyEditor(project);
        editor.GenerateRegularTopology(new RegularTopologyPlan(2, 1, 1, 1, 3));
        var cabinets = editor.GetChildren(editor.Root.Id);
        TopologyNode[] Products(Guid scope) =>
            [.. editor.EnumerateNodes(scope).Where(node => node.Type == NodeType.ProductPosition)];
        var bound = Products(cabinets[0].Id)[1];
        var existing = editor.CreateChannel(bound.Id, "已有");
        editor.CreateChannel(cabinets[0].Id);

        Assert.Equal(5, editor.GetProductPositionsBelow(editor.Root.Id, 1).Count);
        var missing = editor.GetProductPositionsBelow(cabinets[0].Id, 1);
        Assert.Equal(Products(cabinets[0].Id).Except([bound]), missing);
        Assert.Empty(editor.GetProductPositionsBelow(bound.Id, 1));
        Assert.Equal(Products(cabinets[0].Id), editor.GetProductPositionsBelow(cabinets[0].Id, 2));

        foreach (var node in missing) editor.CreateChannel(node.Id);
        editor.Save();

        var reopened = new TopologyEditor(TopologyProject.Open(project.DatabaseFilePath));
        Assert.Empty(reopened.GetProductPositionsBelow(cabinets[0].Id, 1));
        Assert.All(Products(cabinets[0].Id), node => Assert.Equal(1, reopened.GetChannelCount(node.Id)));
        Assert.Equal(existing, Assert.Single(reopened.GetChannels(bound.Id)));
        Assert.Equal(3, reopened.GetProductPositionsBelow(cabinets[1].Id, 1).Count);
    }

    [Fact]
    public void NamingAndDeletion_AreScopedToOwner_AndDoNotReuseIds()
    {
        var (project, editor, cabinet, product) = Setup();
        var first = editor.CreateChannel(cabinet);
        var second = editor.CreateChannel(cabinet);
        Assert.Equal("通道02", second.Name);
        var other = editor.CreateChannel(product, " 通道01 ");
        Assert.Throws<InvalidOperationException>(() => editor.CreateChannel(cabinet, " 通道01 "));
        Assert.Throws<InvalidOperationException>(() => editor.RenameChannel(cabinet, second.Id, first.Name));
        Assert.Throws<ArgumentException>(() => editor.RenameChannel(cabinet, second.Id, "   "));
        Assert.Throws<KeyNotFoundException>(() => editor.DeleteChannel(cabinet, other.Id));
        Assert.Equal(2, editor.GetChannelCount(cabinet));

        editor.RenameChannel(cabinet, second.Id, " 柜内采样 ");
        editor.DeleteChannel(cabinet, first.Id);
        var replacement = editor.CreateChannel(cabinet);
        Assert.Equal(first.Name, replacement.Name);
        Assert.NotEqual(first.Id, replacement.Id);
        editor.Save();

        var reopened = new TopologyEditor(TopologyProject.Open(project.DatabaseFilePath));
        Assert.Equal([new ChannelTwin(second.Id, cabinet, "柜内采样"), replacement], reopened.GetChannels(cabinet));
        Assert.Equal(other, Assert.Single(reopened.GetChannels(product)));
        reopened.RenameChannel(cabinet, second.Id, " 柜内采样 ");
        Assert.False(reopened.HasChanges);
        reopened.DeleteChannel(product, other.Id);
        reopened.Save();
        Assert.Empty(new TopologyEditor(TopologyProject.Open(project.DatabaseFilePath)).GetChannels(product));
    }

    [Fact]
    public void ProjectWithoutChannelTable_OpensEmpty_AndOrdinarySavesPreserveAllSettings()
    {
        var (project, _, cabinet, product) = Setup();
        using (var db = Connect(project))
            Assert.Equal(0, db.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master WHERE name='ChannelTwins'"));
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Empty(reopened.GetChannels());
        var editor = new TopologyEditor(reopened);
        var channel = editor.CreateChannel(product);
        var group = editor.CreateGroup(NodeGroupKind.Control);
        editor.AddToGroup(NodeGroupKind.Control, group.Id, [cabinet]);
        editor.SetBarcodeCount(product, 3);
        editor.Save();

        reopened.Save(reopened.SnapshotTree());
        reopened.Save(reopened.SnapshotTree(), reopened.GetBarcodeDefaults(), reopened.GetControlGroups());
        reopened.RenameNode(cabinet, "柜体A");
        var after = new TopologyEditor(TopologyProject.Open(project.DatabaseFilePath));
        Assert.Equal(group.Id, after.FindGroup(NodeGroupKind.Control, product)?.Id);
        Assert.Equal(3, after.GetNode(product).BarcodeCount);
        Assert.Equal(channel, Assert.Single(after.GetChannels(product)));
        Assert.Empty(after.GetChannels(cabinet));
    }

    [Theory]
    [InlineData("editor")]
    [InlineData("snapshot")]
    [InlineData("direct")]
    public void RemovingSubtree_PrunesOnlyItsChannels_InMemoryAndOnDisk(string operation)
    {
        var (project, editor, cabinet, product) = Setup();
        var other = editor.GetChildren(editor.Root.Id)[0];
        var retained = editor.CreateChannel(other.Id);
        editor.CreateChannel(cabinet);
        editor.CreateChannel(product);
        editor.Save();

        if (operation == "editor")
        {
            var change = new TopologyEditor(project);
            var (targets, descendants) = change.PreviewReduction(change.Root.Id, 1, out var channelCount);
            Assert.Equal(1, descendants);
            Assert.Equal(2, channelCount);
            Assert.Equal(cabinet, Assert.Single(targets).Id);
            change.SetChildCount(change.Root.Id, 1);
            Assert.Equal(0, change.GetChannelCount(product));
            Assert.Equal(3, project.GetChannels().Count);
            change.Save();
        }
        else if (operation == "snapshot")
        {
            var snapshot = project.SnapshotTree();
            snapshot.RemoveNode(cabinet);
            project.Save(snapshot);
        }
        else project.RemoveNode(cabinet);

        Assert.Equal(retained, Assert.Single(project.GetChannels()));
        var next = new TopologyEditor(project);
        next.SetChildCount(next.Root.Id, 2);
        Assert.Empty(next.GetChannels(next.GetChildren(next.Root.Id)[1].Id));
        next.Save();
        Assert.Equal(retained, Assert.Single(TopologyProject.Open(project.DatabaseFilePath).GetChannels()));
    }

    [Fact]
    public void ConcurrentEdit_RejectsStaleSave_AndReloadRefreshesChannels()
    {
        var (project, editor, cabinet, _) = Setup();
        var other = TopologyProject.Open(project.DatabaseFilePath);
        var channel = editor.CreateChannel(cabinet);
        editor.Save();
        Assert.Throws<InvalidOperationException>(() => other.RenameNode(cabinet, "过期写入"));
        other.Reload();
        Assert.Equal(channel, Assert.Single(other.GetChannels()));
        var stale = new TopologyEditor(other);
        stale.DeleteChannel(cabinet, channel.Id);
        other.Reload();
        Assert.Throws<InvalidOperationException>(() => stale.Save());
        Assert.True(stale.HasChanges);
    }

    [Fact]
    public void InvalidChannelOwnershipAndDuplicates_CannotReplaceSavedProject()
    {
        var (project, editor, cabinet, product) = Setup();
        var original = editor.CreateChannel(cabinet);
        editor.Save();
        var snapshot = project.SnapshotTree();
        void Save(params ChannelTwin[] channels) =>
            project.Save(snapshot, project.GetBarcodeDefaults(), project.GetControlGroups(), channels);
        Assert.Throws<ArgumentException>(() => new ChannelTwin(Guid.NewGuid(), cabinet, "错误标识"));
        Assert.Throws<InvalidOperationException>(() => Save(new ChannelTwin(original.Id, snapshot.Root.Id, "根")));
        Assert.Throws<InvalidOperationException>(() => Save(new ChannelTwin(original.Id, Guid.CreateVersion7(), "缺失")));
        Assert.Throws<InvalidOperationException>(() => Save(original, new ChannelTwin(original.Id, product, "重复")));
        Assert.Throws<InvalidOperationException>(() => Save(original, new ChannelTwin(Guid.CreateVersion7(), cabinet, original.Name)));
        Assert.Equal(original, Assert.Single(TopologyProject.Open(project.DatabaseFilePath).GetChannels()));

        using (var db = Connect(project))
            db.Execute("UPDATE ChannelTwins SET NodeId = @root", new { root = project.Root.Id.ToString("D") });
        Assert.False(TopologyProject.TryOpen(project.DatabaseFilePath, out _, out var error));
        Assert.Contains("通道", error);
    }

    [Fact]
    public void ChannelWriteFailure_RollsBackTopologyAndRetainsEditableDraft()
    {
        var (project, editor, cabinet, product) = Setup();
        var original = editor.CreateChannel(cabinet);
        editor.Save();
        using (var db = Connect(project))
            db.Execute("CREATE TRIGGER RejectChannel BEFORE INSERT ON ChannelTwins BEGIN SELECT RAISE(ABORT, 'reject'); END;");
        var change = new TopologyEditor(project);
        change.RenameChannel(cabinet, original.Id, "待保存");
        change.SetChildCount(cabinet, 0);
        Assert.Throws<SqliteException>(() => change.Save());
        Assert.True(change.HasChanges);
        Assert.Equal(original, Assert.Single(project.GetChannels()));
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(original, Assert.Single(reopened.GetChannels()));
        Assert.True(reopened.TryGetNode(product, out _));
        using (var db = Connect(project)) db.Execute("DROP TRIGGER RejectChannel;");
        change.Save();
        Assert.Equal("待保存", Assert.Single(project.GetChannels()).Name);
    }

    private (TopologyProject Project, TopologyEditor Editor, Guid Cabinet, Guid Product) Setup()
    {
        var plan = new RegularTopologyPlan(new TopologyProfile(false, false, false), [2, 1]);
        var project = TopologyProject.Create(_directory, "通道测试", plan);
        var cabinet = project.GetChildren(project.Root.Id)[1].Id;
        return (project, new TopologyEditor(project), cabinet, project.GetChildren(cabinet)[0].Id);
    }

    private static SqliteConnection Connect(TopologyProject project)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = project.DatabaseFilePath,
            Pooling = false
        }.ConnectionString);
        connection.Open();
        return connection;
    }
}
