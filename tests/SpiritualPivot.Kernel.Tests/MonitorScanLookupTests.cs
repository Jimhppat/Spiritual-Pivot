using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>监控条码按会话新旧查找与只读打开的测试。</summary>
public sealed class MonitorScanLookupTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SpiritualPivot.MonitorScan.");
    private readonly TopologyProject _project;
    private readonly Guid[] _products;

    /// <summary>一个柜体三个产品位，各两个条码。</summary>
    public MonitorScanLookupTests()
    {
        _project = TopologyProject.Create(_directory.FullName, "监控", new RegularTopologyPlan(new TopologyProfile(false, false, false), [1, 3]));
        var editor = new TopologyEditor(_project);
        _products = [.. editor.EnumerateNodes(editor.Root.Id).Where(node => node.Type == NodeType.ProductPosition).Select(node => node.Id)];
        editor.SetBarcodeCount(_products, 2);
        editor.Save();
    }

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void OlderActiveSession_DoesNotOverrideNewerSessionOnDisk()
    {
        using var active = Store(day: 1, scope: null, (0, 1, "OLD"));
        Save(day: 2, scope: null, (0, 1, "NEW"));

        var result = Find(active);

        Assert.True(result.IsComplete);
        Assert.Equal(["NEW", null], result.Products[_products[0]].Slots);
    }

    [Fact]
    public void NewestActiveSession_IsReadFromMemory_WithoutTouchingTheLockedFile()
    {
        Save(day: 1, scope: null, (0, 1, "OLD"));
        using var active = Store(day: 2, scope: null, (0, 1, "NOW"));

        Assert.Equal(["NOW", null], Find(active).Products[_products[0]].Slots);
        // 不提供内存副本时，被占用的最新文件让结果未知。
        var locked = Find();
        Assert.False(locked.IsComplete);
        Assert.Empty(locked.Products);
    }

    [Fact]
    public void ActiveSessionOutsideCurrentMode_IsIgnored()
    {
        using var simulated = Store(day: 3, scope: null, simulated: true, (0, 1, "SIM"));
        Save(day: 1, scope: null, (0, 1, "REAL"));

        Assert.Equal("REAL", Find(simulated).Products[_products[0]].Slots[0]);
        Assert.Equal("SIM", Find(simulated, simulated: true).Products[_products[0]].Slots[0]);
    }

    [Fact]
    public void EachProduct_UsesItsOwnLatestSession_AndClearedSlotsStayEmpty()
    {
        Save(day: 1, scope: null, (0, 1, "A1"), (0, 2, "A2"), (1, 1, "B1"), (1, 2, "B2"));
        Save(day: 2, scope: 1, (1, 2, "B3"));
        Save(day: 3, scope: 2);

        var result = Find();

        Assert.Equal(["A1", "A2"], result.Products[_products[0]].Slots);
        Assert.Equal([null, "B3"], result.Products[_products[1]].Slots);
        Assert.Equal((0, 2), (result.Products[_products[2]].ScannedCount, result.Products[_products[2]].ExpectedCount));
        Assert.NotEqual(result.Products[_products[0]].SessionId, result.Products[_products[1]].SessionId);
    }

    [Fact]
    public void ChangedCountOrOtherProject_IsNotMatched_AndUnconfiguredProductsAreSkipped()
    {
        Save(day: 1, scope: null, (0, 1, "A1"));
        var source = MonitorScanLookup.Capture(_project, simulated: false, null, null);

        var changed = MonitorScanLookup.Find(source, new Dictionary<Guid, int> { [_products[0]] = 3, [_products[1]] = 2 }, default);
        Assert.Equal([_products[1]], changed.Products.Keys);
        Assert.Empty(MonitorScanLookup.Find(source with { ProjectId = Guid.CreateVersion7() }, Expected(), default).Products);
        Assert.True(MonitorScanLookup.Find(source, new Dictionary<Guid, int>(), default).IsComplete);
    }

    [Fact]
    public void UnreadableNewerFile_KeepsVerifiedProducts_AndLeavesTheRestUnknown()
    {
        Save(day: 1, scope: null, (0, 1, "STALE"), (1, 1, "STALE2"));
        var broken = Save(day: 2, scope: null);
        File.WriteAllText(broken, "这不是数据库，只是一段足够长的文本内容。");
        Save(day: 3, scope: 1, (1, 1, "B1"));

        var result = Find();

        Assert.False(result.IsComplete);
        Assert.Equal([_products[1]], result.Products.Keys);
        Assert.Equal("B1", result.Products[_products[1]].Slots[0]);
    }

    [Fact]
    public void Capture_IsIndependentOfLaterScans_AndCancellationStopsTheSearch()
    {
        var session = NewSession(day: 1, scope: null, []);
        Save(day: 1, scope: null);
        var source = MonitorScanLookup.Capture(_project, simulated: false, "会话.scan.db", session);
        session.Fill(new(_products[0], 1), "LATER");

        Assert.Equal([null, null], source.Active!.Products[_products[0]]);
        Assert.Throws<OperationCanceledException>(() => MonitorScanLookup.Find(source, Expected(), new CancellationToken(canceled: true)));
    }

    [Fact]
    public void ReadOnlySnapshot_ReadsBothFormats_ReleasesTheFile_AndRejectsUnknownOnes()
    {
        var path = Save(day: 1, scope: null, (0, 2, "A2"));
        Assert.Equal("A2", SqliteScanSessionStore.ReadOnlySnapshot(path).GetNode(_products[0]).GetBarcode(2));

        Execute(path, "ALTER TABLE ScanSession DROP COLUMN ControlGroupName; ALTER TABLE ScanSession DROP COLUMN ControlGroupId; PRAGMA user_version = 1;");
        Assert.Equal("A2", SqliteScanSessionStore.ReadOnlySnapshot(path).GetNode(_products[0]).GetBarcode(2));

        // 只读之后仍可独占打开，打开期间不可再读。
        var (store, _) = SqliteScanSessionStore.Open(path);
        using (store) Assert.ThrowsAny<Exception>(() => SqliteScanSessionStore.ReadOnlySnapshot(path));

        Execute(path, "PRAGMA user_version = 9;");
        Assert.Throws<InvalidDataException>(() => SqliteScanSessionStore.ReadOnlySnapshot(path));
        File.Delete(path);
        Assert.Throws<SqliteException>(() => SqliteScanSessionStore.ReadOnlySnapshot(path));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ExternalActiveSessionOutsideScansDirectory_ReturnsLiveBarcodes()
    {
        var session = NewSession(day: 2, scope: null, []);
        session.Fill(new(_products[0], 1), "EXT-001");
        var externalPath = Path.Combine(_directory.FullName, "external.scan.db");
        var source = MonitorScanLookup.Capture(_project, simulated: false, externalPath, session);

        var result = MonitorScanLookup.Find(source, Expected(), default);
        Assert.True(result.IsComplete);
        Assert.Equal(["EXT-001", null], result.Products[_products[0]].Slots);
    }

    private MonitorScanResult Find(ActiveSession? active = null, bool simulated = false) => MonitorScanLookup.Find(
        MonitorScanLookup.Capture(_project, simulated, active?.Store.FilePath, active?.Session), Expected(), default);

    private Dictionary<Guid, int> Expected() => _products.ToDictionary(id => id, _ => 2);

    private string Save(int day, int? scope, params (int Product, int Slot, string Value)[] barcodes)
    {
        using var active = Store(day, scope, barcodes);
        return active.Store.FilePath;
    }

    private ActiveSession Store(int day, int? scope, params (int Product, int Slot, string Value)[] barcodes) =>
        Store(day, scope, simulated: false, barcodes);

    private ActiveSession Store(int day, int? scope, bool simulated, params (int Product, int Slot, string Value)[] barcodes)
    {
        var session = NewSession(day, scope, []);
        var store = SqliteScanSessionStore.Create(_project.DatabaseFilePath, session, simulated);
        foreach (var (product, slot, value) in barcodes)
        {
            store.SaveBarcode(new(_products[product], slot), value, Start.AddDays(day));
            session.Fill(new(_products[product], slot), value);
        }
        return new(store, session);
    }

    // 会话标识带时间，用固定日期决定新旧。
    private ScanSession NewSession(int day, int? scope, IEnumerable<(Guid, int, string)> barcodes)
    {
        var at = Start.AddDays(day);
        var draft = ScanSession.Create(_project.SnapshotTree(), scope is int index ? _products[index] : _project.Root.Id);
        return ScanSession.Restore(Guid.CreateVersion7(at), draft.ProjectId, draft.ScopeNodeId, at, draft.Nodes, barcodes);
    }

    private static void Execute(string path, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString);
        connection.Execute(sql);
    }

    private sealed record ActiveSession(SqliteScanSessionStore Store, ScanSession Session) : IDisposable
    {
        public void Dispose() => Store.Dispose();
    }
}
