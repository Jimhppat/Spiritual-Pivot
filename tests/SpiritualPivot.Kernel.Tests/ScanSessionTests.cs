using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Scanning;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class ScanSessionTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "SpiritualPivot.ScanTests",
        Guid.NewGuid().ToString("N"));

    public ScanSessionTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    #region DFS 顺序

    [Fact]
    public void EnumerateDepthFirst_IsPreOrder_ChildrenByPositionNotInsertionOrder()
    {
        var tree = TopologyTree.CreateProject("项目");
        var a = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "A");
        var b = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "B");
        var c = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "C");
        var b1 = tree.AddNode(b.Id, NodeType.Layer, "B1");
        tree.RemoveNode(a.Id);
        var d = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "D"); // 复用物理编号 1，但插入在最后

        var order = tree.EnumerateDepthFirst(tree.Root.Id).Select(static n => n.Name).ToArray();

        Assert.Equal(1, tree.GetPosition(d.Id));
        Assert.Equal(["项目", "D", "B", "B1", "C"], order);
        Assert.Equal(["B", "B1"], tree.EnumerateDepthFirst(b.Id).Select(static n => n.Name));
        Assert.NotNull(c);
        Assert.NotNull(b1);
    }

    [Fact]
    public void Create_SkipsZeroBarcodeNodesButKeepsTheirChildren_AndFreezesPath()
    {
        var (tree, ids) = BuildSampleTree();

        var session = ScanSession.Create(tree, tree.Root.Id);

        Assert.Equal(
            ["柜体01", "柜体01 / 层01 / 槽位01", "柜体01 / 层01 / 槽位01 / 治具01 / 产品位01", "柜体01 / 层01 / 槽位01 / 治具01 / 产品位02"],
            session.Nodes.Select(static n => n.Path));
        Assert.DoesNotContain(session.Nodes, n => n.NodeId == ids.Layer);
        Assert.Equal([0, 1, 2, 3], session.Nodes.Select(static n => n.DfsOrder));
        Assert.Equal(2 + 1 + 2 + 2, session.ExpectedTotal);
        Assert.Equal(new ScanSlot(ids.Cabinet, 1), session.Cursor);
    }

    [Fact]
    public void Create_ScopeWithoutBarcodes_Throws()
    {
        var tree = TopologyTree.CreateProject("项目");
        tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");

        Assert.Throws<InvalidOperationException>(() => ScanSession.Create(tree, tree.Root.Id));
    }

    #endregion

    #region 会话行为

    [Fact]
    public void Scan_AdvancesInDfsOrder_UntilComplete()
    {
        var (tree, _) = BuildSampleTree();
        var session = ScanSession.Create(tree, tree.Root.Id);
        var service = new ScanSessionService(session, new MemoryStore());

        var slots = Enumerable.Range(1, session.ExpectedTotal).Select(i => service.Scan($" SN{i:D3} ")).ToArray();

        Assert.True(session.IsComplete);
        Assert.Null(session.Cursor);
        Assert.Equal(
            session.Nodes.SelectMany(n => Enumerable.Range(1, n.ExpectedCount).Select(s => new ScanSlot(n.NodeId, s))),
            slots);
        Assert.Equal("SN001", session.Nodes[0].GetBarcode(1));
        Assert.All(session.Nodes, n => Assert.Equal(NodeScanStatus.Complete, n.Status));
        Assert.Throws<InvalidOperationException>(() => service.Scan("SN999"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Scan_EmptyValue_IsRejected(string? value)
    {
        var (tree, _) = BuildSampleTree();
        var store = new MemoryStore();
        var service = new ScanSessionService(ScanSession.Create(tree, tree.Root.Id), store);

        Assert.Throws<ArgumentException>(() => service.Scan(value));
        Assert.Empty(store.Saved);
    }

    [Fact]
    public void Scan_DuplicateInSession_IsRejectedWithoutPersisting()
    {
        var (tree, _) = BuildSampleTree();
        var store = new MemoryStore();
        var service = new ScanSessionService(ScanSession.Create(tree, tree.Root.Id), store);
        service.Scan("SN001");

        var ex = Assert.Throws<InvalidOperationException>(() => service.Scan("SN001"));

        Assert.Contains("柜体01", ex.Message);
        Assert.Single(store.Saved);
        Assert.Equal(1, service.Session.ScannedTotal);
    }

    [Fact]
    public void Scan_WhenStoreFails_SessionIsUnchanged()
    {
        var (tree, _) = BuildSampleTree();
        var service = new ScanSessionService(ScanSession.Create(tree, tree.Root.Id), new MemoryStore { Fail = true });

        Assert.Throws<IOException>(() => service.Scan("SN001"));

        Assert.Equal(0, service.Session.ScannedTotal);
    }

    [Fact]
    public void ClearNode_OnlyAffectsThatNode_AndCursorReturnsThere()
    {
        var (tree, ids) = BuildSampleTree();
        var service = new ScanSessionService(ScanSession.Create(tree, tree.Root.Id), new MemoryStore());
        for (var i = 1; i <= 5; i++) service.Scan($"SN{i}");
        var session = service.Session;

        service.ClearNode(ids.Cabinet);

        Assert.Equal(NodeScanStatus.Empty, session.GetNode(ids.Cabinet).Status);
        Assert.Equal(NodeScanStatus.Complete, session.GetNode(ids.Slot).Status);
        Assert.Equal(new ScanSlot(ids.Cabinet, 1), session.Cursor);

        // 被清空的条码可以重新使用，扫满后游标回到 DFS 顺序中的第一个空槽位。
        service.Scan("SN1");
        service.Scan("SN2");
        Assert.Equal(new ScanSlot(ids.Product2, 1), session.Cursor);
    }

    [Fact]
    public void Focus_ScansSelectedNodeFirst_ThenFallsBackToDfsOrder()
    {
        var (tree, ids) = BuildSampleTree();
        var service = new ScanSessionService(ScanSession.Create(tree, tree.Root.Id), new MemoryStore());

        service.Session.Focus(ids.Product2);
        Assert.Equal(new ScanSlot(ids.Product2, 1), service.Scan("P2-1"));
        Assert.Equal(new ScanSlot(ids.Product2, 2), service.Scan("P2-2"));
        Assert.Equal(new ScanSlot(ids.Cabinet, 1), service.Scan("C-1"));
    }

    #endregion

    #region 会话文件

    [Fact]
    public void Store_CreateScanCloseReopen_ResumesFromFirstEmptySlot()
    {
        var (tree, ids) = BuildSampleTree();
        var projectDb = Path.Combine(_tempRoot, "项目.db");
        var session = ScanSession.Create(tree, tree.Root.Id);

        string filePath;
        using (var store = SqliteScanSessionStore.Create(projectDb, session))
        {
            filePath = store.FilePath;
            var service = new ScanSessionService(session, store);
            service.Scan("SN1");
            service.Scan("SN2");
            service.Scan("SN3");
            service.ClearNode(ids.Cabinet);
            service.Scan("SN4");
        }

        Assert.Equal(Path.Combine(_tempRoot, "项目.scans", $"{session.SessionId:D}.scan.db"), filePath);
        Assert.Equal([filePath], SqliteScanSessionStore.ListSessionFiles(projectDb));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(filePath)!, "*.tmp"));

        var (reopenedStore, restored) = SqliteScanSessionStore.Open(filePath);
        using (reopenedStore)
        {
            Assert.Equal(session.SessionId, restored.SessionId);
            Assert.Equal(session.ProjectId, restored.ProjectId);
            Assert.Equal(session.CreatedAt, restored.CreatedAt);
            Assert.Equal(session.Nodes.Select(static n => n.Path), restored.Nodes.Select(static n => n.Path));
            Assert.Equal("SN4", restored.GetNode(ids.Cabinet).GetBarcode(1));
            Assert.Equal("SN3", restored.GetNode(ids.Slot).GetBarcode(1));
            Assert.Equal(new ScanSlot(ids.Cabinet, 2), restored.Cursor);
        }
    }

    [Fact]
    public void Store_SessionIsIndependentOfLaterTopologyChanges()
    {
        var (tree, ids) = BuildSampleTree();
        var projectDb = Path.Combine(_tempRoot, "项目.db");
        var session = ScanSession.Create(tree, tree.Root.Id);
        using (SqliteScanSessionStore.Create(projectDb, session)) { }

        tree.RenameNode(ids.Cabinet, "改名柜体");
        tree.SetBarcodeCount(ids.Cabinet, 64);
        tree.RemoveNode(ids.Product2);

        var (store, restored) = SqliteScanSessionStore.Open(SqliteScanSessionStore.ListSessionFiles(projectDb)[0]);
        using (store)
        {
            Assert.Equal("柜体01", restored.GetNode(ids.Cabinet).Name);
            Assert.Equal(2, restored.GetNode(ids.Cabinet).ExpectedCount);
            Assert.Equal(4, restored.Nodes.Count);
        }
    }

    [Fact]
    public void Store_SecondOpenWhileInUse_IsRejected()
    {
        var (tree, _) = BuildSampleTree();
        using var store = SqliteScanSessionStore.Create(Path.Combine(_tempRoot, "项目.db"), ScanSession.Create(tree, tree.Root.Id));

        Assert.Throws<IOException>(() => SqliteScanSessionStore.Open(store.FilePath));
    }

    [Fact]
    public void Store_DuplicateValueIsAlsoRejectedByDatabase()
    {
        var (tree, ids) = BuildSampleTree();
        using var store = SqliteScanSessionStore.Create(Path.Combine(_tempRoot, "项目.db"), ScanSession.Create(tree, tree.Root.Id));
        store.SaveBarcode(new ScanSlot(ids.Cabinet, 1), "SN1", DateTimeOffset.UtcNow);

        Assert.Throws<SqliteException>(() =>
            store.SaveBarcode(new ScanSlot(ids.Cabinet, 2), "SN1", DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Store_CorruptedSlotIndex_IsReportedAsInvalidData()
    {
        var (tree, ids) = BuildSampleTree();
        var projectDb = Path.Combine(_tempRoot, "项目.db");
        string filePath;
        using (var store = SqliteScanSessionStore.Create(projectDb, ScanSession.Create(tree, tree.Root.Id)))
        {
            filePath = store.FilePath;
            store.SaveBarcode(new ScanSlot(ids.Slot, 5), "SN1", DateTimeOffset.UtcNow); // 槽位只有 1 个
        }

        Assert.Throws<InvalidDataException>(() => SqliteScanSessionStore.Open(filePath));
    }

    [Fact]
    public void Store_NonEmptySessionOnCreate_AndGarbageFileOnOpenOrSnapshot_AreRejected()
    {
        var (tree, ids) = BuildSampleTree();
        var projectDb = Path.Combine(_tempRoot, "项目.db");
        var populated = ScanSession.Create(tree, tree.Root.Id);
        populated.Fill(new(ids.Cabinet, 1), "SN1");
        Assert.Throws<ArgumentException>(() => SqliteScanSessionStore.Create(projectDb, populated));

        var garbage = Path.Combine(_tempRoot, "garbage.scan.db");
        File.WriteAllText(garbage, new string('!', 4096));
        Assert.Throws<InvalidDataException>(() => SqliteScanSessionStore.Open(garbage));
        Assert.Throws<InvalidDataException>(() => SqliteScanSessionStore.ReadOnlySnapshot(garbage));
    }

    #endregion

    /// <summary>
    /// 柜体01(2 码) / 层01(0 码) / 槽位01(1 码) / 治具01(0 码) / 产品位01、产品位02(各 2 码)。
    /// </summary>
    private static (TopologyTree Tree, (Guid Cabinet, Guid Layer, Guid Slot, Guid Product1, Guid Product2) Ids) BuildSampleTree()
    {
        var tree = TopologyTree.CreateProject("项目");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var layer = tree.AddNode(cabinet.Id, NodeType.Layer, "层01");
        var slot = tree.AddNode(layer.Id, NodeType.Slot, "槽位01");
        var fixture = tree.AddNode(slot.Id, NodeType.Fixture, "治具01");
        var product1 = tree.AddNode(fixture.Id, NodeType.ProductPosition, "产品位01");
        var product2 = tree.AddNode(fixture.Id, NodeType.ProductPosition, "产品位02");
        tree.SetBarcodeCount(cabinet.Id, 2);
        tree.SetBarcodeCount(slot.Id, 1);
        tree.SetBarcodeCount(product1.Id, 2);
        tree.SetBarcodeCount(product2.Id, 2);
        return (tree, (cabinet.Id, layer.Id, slot.Id, product1.Id, product2.Id));
    }

    private sealed class MemoryStore : IScanSessionStore
    {
        public bool Fail { get; init; }

        public List<(ScanSlot Slot, string Value)> Saved { get; } = [];

        public void SaveBarcode(ScanSlot slot, string value, DateTimeOffset scannedAt)
        {
            if (Fail) throw new IOException("模拟磁盘写入失败");
            Saved.Add((slot, value));
        }

        public void ClearNode(Guid nodeId) => Saved.RemoveAll(entry => entry.Slot.NodeId == nodeId);

        public void Dispose()
        {
        }
    }
}
