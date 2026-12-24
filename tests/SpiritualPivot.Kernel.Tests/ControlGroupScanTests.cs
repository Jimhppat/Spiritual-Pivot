using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class ControlGroupScanTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "SpiritualPivot.ControlGroupScanTests",
        Guid.NewGuid().ToString("N"));

    public ControlGroupScanTests()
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
    public void CreateForControlGroup_StartsFromEachSubtreeRootInPhysicalOrder()
    {
        var (tree, ids) = BuildTree();
        var group = new NodeGroup(NodeGroupKind.Control, Guid.CreateVersion7(), "控制组01", [ids.Cabinet2Layer1, ids.Cabinet1]);

        var session = ScanSession.CreateForControlGroup(tree, group);

        Assert.Equal(new[] { ids.Cabinet1, ids.Cabinet2Layer1 }, group.GetRootIds(tree));
        Assert.Equal(ids.Cabinet1, session.ScopeNodeId);
        Assert.Equal(group.Id, session.ControlGroupId);
        Assert.Equal("控制组01", session.ControlGroupName);
        // 柜体01/层01 没有条码，跳过它但保留其槽位；柜体02 本身和组外的 柜体02/层02 不参与扫码。
        Assert.Equal(
            new[] { ids.Cabinet1, ids.Cabinet1Layer1Slot1, ids.Cabinet1Layer2, ids.Cabinet2Layer1, ids.Cabinet2Layer1Slot1 },
            session.Nodes.Select(static node => node.NodeId));
        Assert.Equal(7, session.ExpectedTotal);
        Assert.Equal(new ScanSlot(ids.Cabinet1, 1), session.Cursor);
    }

    [Fact]
    public void CreateForControlGroup_RejectsEmptyInvalidOrBarcodeFreeGroups()
    {
        var (tree, ids) = BuildTree();

        Assert.Throws<InvalidOperationException>(() =>
            ScanSession.CreateForControlGroup(tree, new NodeGroup(NodeGroupKind.Control, Guid.CreateVersion7(), "空组", [])));
        Assert.Throws<InvalidOperationException>(() =>
            ScanSession.CreateForControlGroup(tree, new NodeGroup(NodeGroupKind.Control, Guid.CreateVersion7(), "无条码", [ids.Cabinet3])));
        Assert.Throws<InvalidOperationException>(() =>
            ScanSession.CreateForControlGroup(tree, new NodeGroup(NodeGroupKind.Control, Guid.CreateVersion7(), "失效组", [Guid.CreateVersion7()])));
    }

    [Fact]
    public void HasSameScanOrder_DetectsChangedBarcodeConfiguration()
    {
        var (tree, ids) = BuildTree();
        var group = new NodeGroup(NodeGroupKind.Control, Guid.CreateVersion7(), "控制组01", [ids.Cabinet1]);
        var session = ScanSession.CreateForControlGroup(tree, group);

        Assert.True(session.HasSameScanOrder(ScanSession.CreateForControlGroup(tree, group)));

        tree.SetBarcodeCount(ids.Cabinet1Layer2, 3);
        Assert.False(session.HasSameScanOrder(ScanSession.CreateForControlGroup(tree, group)));
    }

    [Fact]
    public void Store_ControlGroupSession_KeepsGroupAndIsFoundAsLatestOfThatGroup()
    {
        var (tree, ids) = BuildTree();
        var projectDb = Path.Combine(_tempRoot, "项目.db");
        var groupA = new NodeGroup(NodeGroupKind.Control, Guid.CreateVersion7(), "控制组01", [ids.Cabinet1]);
        var groupB = new NodeGroup(NodeGroupKind.Control, Guid.CreateVersion7(), "控制组02", [ids.Cabinet2Layer1]);
        Assert.Null(SqliteScanSessionStore.FindLatestSessionFile(projectDb, groupA.Id));

        // 会话文件名是 UUID v7，按毫秒时间排序；间隔几毫秒保证先后顺序确定。
        string CreateFile(ScanSession session)
        {
            Thread.Sleep(5);
            using var store = SqliteScanSessionStore.Create(projectDb, session);
            return store.FilePath;
        }

        CreateFile(ScanSession.CreateForControlGroup(tree, groupA));
        CreateFile(ScanSession.Create(tree, tree.Root.Id));
        var onlyB = CreateFile(ScanSession.CreateForControlGroup(tree, groupB));
        var latestA = CreateFile(ScanSession.CreateForControlGroup(tree, groupA));
        CreateFile(ScanSession.Create(tree, tree.Root.Id));

        Assert.Equal(latestA, SqliteScanSessionStore.FindLatestSessionFile(projectDb, groupA.Id));
        Assert.Equal(onlyB, SqliteScanSessionStore.FindLatestSessionFile(projectDb, groupB.Id));

        var (store, restored) = SqliteScanSessionStore.Open(latestA);
        using (store)
        {
            Assert.Equal(groupA.Id, restored.ControlGroupId);
            Assert.Equal("控制组01", restored.ControlGroupName);
            Assert.Equal(ids.Cabinet1, restored.ScopeNodeId);
            Assert.Equal(4, restored.ExpectedTotal);
        }
    }

    [Fact]
    public void Store_NewerSessionInUse_IsNotSkippedToResumeAnOlderOne()
    {
        var (tree, ids) = BuildTree();
        var projectDb = Path.Combine(_tempRoot, "项目.db");
        var group = new NodeGroup(NodeGroupKind.Control, Guid.CreateVersion7(), "控制组01", [ids.Cabinet1]);
        using (SqliteScanSessionStore.Create(projectDb, ScanSession.CreateForControlGroup(tree, group))) { }
        Thread.Sleep(5);

        using var inUse = SqliteScanSessionStore.Create(projectDb, ScanSession.CreateForControlGroup(tree, group));

        Assert.Null(SqliteScanSessionStore.FindLatestSessionFile(projectDb, group.Id));
    }

    [Fact]
    public void Store_SimulatedSessions_NeverMixWithRealOnes()
    {
        var (tree, ids) = BuildTree();
        var projectDb = Path.Combine(_tempRoot, "项目.db");
        var group = new NodeGroup(NodeGroupKind.Control, Guid.CreateVersion7(), "控制组01", [ids.Cabinet1]);
        string CreateFile(bool simulated)
        {
            using var store = SqliteScanSessionStore.Create(projectDb, ScanSession.CreateForControlGroup(tree, group), simulated);
            return store.FilePath;
        }

        var simulatedFile = CreateFile(simulated: true);
        Assert.Equal(Path.Combine(_tempRoot, "项目.sim-scans"), Path.GetDirectoryName(simulatedFile));
        Assert.Null(SqliteScanSessionStore.FindLatestSessionFile(projectDb, group.Id));
        Assert.Empty(SqliteScanSessionStore.ListSessionFiles(projectDb));

        var realFile = CreateFile(simulated: false);
        Assert.Equal(realFile, SqliteScanSessionStore.FindLatestSessionFile(projectDb, group.Id));
        Assert.Equal(simulatedFile, SqliteScanSessionStore.FindLatestSessionFile(projectDb, group.Id, simulated: true));
        Assert.Equal([simulatedFile], SqliteScanSessionStore.ListSessionFiles(projectDb, simulated: true));
    }

    [Fact]
    public void Store_FormatVersion1File_StillOpensAsOrdinarySession()
    {
        var (tree, _) = BuildTree();
        var projectDb = Path.Combine(_tempRoot, "项目.db");
        string filePath;
        using (var store = SqliteScanSessionStore.Create(projectDb, ScanSession.Create(tree, tree.Root.Id)))
        {
            filePath = store.FilePath;
        }

        using (var connection = OpenRawConnection(filePath))
        {
            connection.Execute(
                """
                ALTER TABLE ScanSession DROP COLUMN ControlGroupName;
                ALTER TABLE ScanSession DROP COLUMN ControlGroupId;
                PRAGMA user_version = 1;
                """);
        }

        var (reopened, restored) = SqliteScanSessionStore.Open(filePath);
        using (reopened)
        {
            Assert.Null(restored.ControlGroupId);
            Assert.Null(restored.ControlGroupName);
            Assert.Equal(tree.Root.Id, restored.ScopeNodeId);
        }

        Assert.Null(SqliteScanSessionStore.FindLatestSessionFile(projectDb, Guid.CreateVersion7()));
    }

    /// <summary>
    /// 柜体01(1 码) / 层01(0 码) / 槽位01(2 码)；柜体01 / 层02(1 码)；
    /// 柜体02(1 码) / 层01(2 码) / 槽位01(1 码)；柜体02 / 层02(1 码)；柜体03(0 码，无下级)。
    /// </summary>
    private static (TopologyTree Tree, Ids Ids) BuildTree()
    {
        var tree = TopologyTree.CreateProject("项目");
        var cabinet1 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01", 1);
        var cabinet1Layer1 = tree.AddNode(cabinet1.Id, NodeType.Layer, "层01", 0);
        var cabinet1Layer1Slot1 = tree.AddNode(cabinet1Layer1.Id, NodeType.Slot, "槽位01", 2);
        var cabinet1Layer2 = tree.AddNode(cabinet1.Id, NodeType.Layer, "层02", 1);
        var cabinet2 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体02", 1);
        var cabinet2Layer1 = tree.AddNode(cabinet2.Id, NodeType.Layer, "层01", 2);
        var cabinet2Layer1Slot1 = tree.AddNode(cabinet2Layer1.Id, NodeType.Slot, "槽位01", 1);
        tree.AddNode(cabinet2.Id, NodeType.Layer, "层02", 1);
        var cabinet3 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体03", 0);
        return (tree, new Ids(
            cabinet1.Id, cabinet1Layer1Slot1.Id, cabinet1Layer2.Id,
            cabinet2Layer1.Id, cabinet2Layer1Slot1.Id, cabinet3.Id));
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

    private sealed record Ids(
        Guid Cabinet1,
        Guid Cabinet1Layer1Slot1,
        Guid Cabinet1Layer2,
        Guid Cabinet2Layer1,
        Guid Cabinet2Layer1Slot1,
        Guid Cabinet3);
}
