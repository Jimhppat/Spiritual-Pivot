using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Analytics;
using SpiritualPivot.Kernel.Analytics;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Persistence.Analytics;
using Xunit;
using static SpiritualPivot.Kernel.Tests.ProductionSamples;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>产能记录库的读写、重试与结构校验测试。</summary>
public sealed class ProductionStoreTests : IDisposable
{
    private static readonly ProductionQueryFilter All = new(null, T0.AddYears(-1), T0.AddYears(1), null);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Production.");

    private string DatabasePath => Path.Combine(_directory.FullName, "analytics", "production.db");

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public async Task Records_RoundTripCompletely()
    {
        ProductionRecord[] records =
        [
            Record(ProductState.Pass, T0, Context(model: null, groupPath: null), barcodes: ["001", "\"引号\",\u001d'"]),
            Record(ProductState.Fail, T0.AddTicks(1), measured: 0.1 + 0.2, endReason: "过温"),
            Record(ProductState.Aborted, T0.AddTicks(2), Context(simulated: true), endReason: "人工停止"),
            new(Context(), ["S"], ProductState.Fail, T0, T0.AddTicks(3), Violation(T0) with { MinLimit = null, StageName = null })
        ];
        foreach (var record in records) await Store().AppendAsync(record);

        var loaded = await Store().QueryAsync(All);
        Assert.Equal(records.Reverse().Select(ProductionRow.From), loaded.Select(ProductionRow.From));
        Assert.Equal(["001", "\"引号\",\u001d'"], loaded[3].Barcodes);
        Assert.Equal(records[1].Violation, loaded[2].Violation);
    }

    [Fact]
    public async Task Retry_FromANewStoreSucceedsOnce_AndConflictsAreRejected()
    {
        var context = Context();
        await Store().AppendAsync(Create());
        await Store().AppendAsync(Create());
        // 同一时刻换个时差表示，仍是同一条。
        await Store().AppendAsync(Create(offset: 8));
        Assert.Single(await Store().QueryAsync(All));

        ProductionRecord[] conflicts =
        [
            Create(barcodes: ["B", "A"]), Create(measured: 14), Create(reason: "别的"),
            new(context, ["A", "B"], ProductState.Pass, T0, T0.AddMinutes(1))
        ];
        foreach (var conflict in conflicts)
            await Assert.ThrowsAsync<InvalidOperationException>(() => Store().AppendAsync(conflict));
        Assert.Equal(ProductionRow.From(Create()), ProductionRow.From(Assert.Single(await Store().QueryAsync(All))));

        ProductionRecord Create(string[]? barcodes = null, double measured = 13, string reason = "过温", int offset = 0) =>
            new(context, barcodes ?? ["A", "B"], ProductState.Fail, T0.ToOffset(TimeSpan.FromHours(offset)), T0.AddMinutes(1),
                new(SpiritualPivot.Kernel.Channels.Quantity.Voltage, measured, 11, 12, Group, T0, "满载"), reason);
    }

    [Fact]
    public async Task ParallelWriters_ShareOneNewDatabase()
    {
        // 首次建库的竞争窗口很短，换新库多跑几轮。
        for (var round = 0; round < 12; round++)
        {
            var path = Path.Combine(_directory.FullName, $"{round}.db");
            await Task.WhenAll(Enumerable.Range(0, 4).Select(i =>
                new SqliteProductionStore(path).AppendAsync(Record(ProductState.Pass, T0.AddMinutes(i)))));
            Assert.Equal(4, (await new SqliteProductionStore(path).QueryAsync(All)).Count);
        }

        await Store().AppendAsync(Record(ProductState.Pass, T0));
        using var connection = Open();
        Assert.Equal("wal", connection.ExecuteScalar<string>("PRAGMA journal_mode;"));
    }

    [Fact]
    public async Task Query_IsolatesProjectModeAndTime_NewestFirst()
    {
        var other = Guid.CreateVersion7();
        var start = Record(ProductState.Pass, T0);
        var inside = Record(ProductState.Pass, T0.AddMinutes(1));
        foreach (var record in new[]
                 {
                     start, inside, Record(ProductState.Pass, T0.AddHours(1)), Record(ProductState.Pass, T0.AddTicks(-1)),
                     Record(ProductState.Pass, T0, Context(simulated: true)), Record(ProductState.Pass, T0, Context(project: other))
                 })
            await Store().AppendAsync(record);

        var hour = new ProductionQueryFilter(Project, T0, T0.AddHours(1), false);
        Assert.Equal([inside.RecordId, start.RecordId], (await Store().QueryAsync(hour)).Select(record => record.RecordId));
        Assert.True(Assert.Single(await Store().QueryAsync(hour with { IsSimulated = true })).IsSimulated);
        Assert.Equal(3, (await Store().QueryAsync(hour with { IsSimulated = null })).Count);
        Assert.Equal(4, (await Store().QueryAsync(hour with { ProjectId = null, IsSimulated = null })).Count);
        Assert.Equal(other, Assert.Single(await Store().QueryAsync(hour with { ProjectId = other })).ProjectId);
    }

    [Fact]
    public async Task UninitializedDatabase_ReadsEmpty_AndTheNextWriteCreatesIt()
    {
        Assert.Empty(await Store().QueryAsync(All));
        Assert.False(Directory.Exists(Path.GetDirectoryName(DatabasePath)));

        // 首次写入中断：只留下空库或已切到 WAL 的空库。
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        File.WriteAllBytes(DatabasePath, []);
        Assert.Empty(await Store().QueryAsync(All));
        using (var connection = Open()) connection.Execute("PRAGMA journal_mode = WAL;");
        Assert.Empty(await Store().QueryAsync(All));

        await Store().AppendAsync(Record(ProductState.Pass, T0));
        Assert.Single(await Store().QueryAsync(All));
    }

    [Theory]
    [InlineData("PRAGMA user_version = 2;")]
    [InlineData("PRAGMA user_version = 0;")]
    [InlineData("DROP TABLE ProductionRecords;")]
    [InlineData("ALTER TABLE ProductionRecords ADD COLUMN Extra TEXT;")]
    [InlineData("ALTER TABLE ProductionRecords DROP COLUMN EndReason;")]
    public async Task OtherVersionsOrStructures_AreRejectedForReadAndWrite(string change)
    {
        await Store().AppendAsync(Record(ProductState.Pass, T0));
        using (var connection = Open()) connection.Execute(change);
        await Assert.ThrowsAsync<InvalidDataException>(() => Store().QueryAsync(All));
        await Assert.ThrowsAsync<InvalidDataException>(() => Store().AppendAsync(Record(ProductState.Pass, T0)));
    }

    [Theory]
    [InlineData("UPDATE ProductionRecords SET Outcome = 9;")]
    [InlineData("UPDATE ProductionRecords SET IsSimulated = 2;")]
    [InlineData("UPDATE ProductionRecords SET BarcodesJson = 'x';")]
    [InlineData("UPDATE ProductionRecords SET ViolationValue = NULL;")]
    [InlineData("UPDATE ProductionRecords SET ProjectId = 'x';")]
    public async Task DamagedRow_IsAnError_NotAnEmptyResult(string change)
    {
        await Store().AppendAsync(Record(ProductState.Fail, T0));
        using (var connection = Open()) connection.Execute(change);
        await Assert.ThrowsAsync<InvalidDataException>(() => Store().QueryAsync(All));
    }

    [Fact]
    public async Task DamagedFileOrCancellation_IsReported()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        File.WriteAllText(DatabasePath, new string('x', 4096));
        await Assert.ThrowsAsync<InvalidDataException>(() => Store().QueryAsync(All));
        await Assert.ThrowsAsync<InvalidDataException>(() => Store().AppendAsync(Record(ProductState.Pass, T0)));
        File.Delete(DatabasePath);

        var cancelled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store().AppendAsync(Record(ProductState.Pass, T0), cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store().QueryAsync(All, cancelled));
        Assert.False(File.Exists(DatabasePath));
    }

    [Fact]
    public async Task ForeignNonEmptyZeroVersionDatabase_IsRejectedWithoutMutation()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        using (var conn = Open()) conn.Execute("CREATE TABLE ForeignTable (Id INTEGER PRIMARY KEY);");

        await Assert.ThrowsAsync<InvalidDataException>(() => Store().QueryAsync(All));
        await Assert.ThrowsAsync<InvalidDataException>(() => Store().AppendAsync(Record(ProductState.Pass, T0)));

        using var verify = Open();
        Assert.Equal(0, verify.ExecuteScalar<long>("PRAGMA user_version;"));
        Assert.Equal(["ForeignTable"], verify.Query<string>("SELECT name FROM sqlite_master WHERE type='table';").ToArray());
    }

    [Fact]
    public async Task PassRowWithStrayViolationColumns_IsRejectedAsInvalidData()
    {
        await Store().AppendAsync(Record(ProductState.Pass, T0));
        using (var connection = Open()) connection.Execute("UPDATE ProductionRecords SET ViolationMin = 10.0;");
        await Assert.ThrowsAsync<InvalidDataException>(() => Store().QueryAsync(All));
    }

    private SqliteProductionStore Store() => new(DatabasePath);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        connection.Open();
        return connection;
    }
}
