using System.Diagnostics;
using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Analytics;
using SpiritualPivot.Kernel.Analytics;

namespace SpiritualPivot.Persistence.Analytics;

/// <summary>本机独立的产能记录库，只追加。</summary>
public sealed class SqliteProductionStore : IProductionRecordStore
{
    private const int FormatVersion = 1;
    private const string TableName = "ProductionRecords";

    // 建表、写入和结构检查共用这一份列定义。
    private static readonly (string Name, string Type, bool Required)[] Columns =
    [
        ("RecordId", "TEXT", true), ("ProjectId", "TEXT", true), ("ProjectName", "TEXT", true), ("IsSimulated", "INTEGER", true),
        ("NodeId", "TEXT", true), ("PositionPath", "TEXT", true), ("ControlGroupId", "TEXT", false), ("ControlGroupPath", "TEXT", false),
        ("BarcodesJson", "TEXT", true), ("RecipeName", "TEXT", true), ("ProductModel", "TEXT", false), ("Outcome", "INTEGER", true),
        ("StartedAtUtc", "INTEGER", true), ("EndedAtUtc", "INTEGER", true), ("ViolationQuantity", "INTEGER", false),
        ("ViolationValue", "REAL", false), ("ViolationMin", "REAL", false), ("ViolationMax", "REAL", false),
        ("ViolationChannelId", "TEXT", false), ("ViolationAtUtc", "INTEGER", false), ("ViolationStage", "TEXT", false),
        ("EndReason", "TEXT", false)
    ];

    private static readonly string ColumnList = string.Join(", ", Columns.Select(static column => column.Name));

    private static readonly string CreateSchemaSql = $"""
        CREATE TABLE {TableName} (
            {string.Join(",\n    ", Columns.Select(static column => $"{column.Name} {column.Type}{(column.Required ? " NOT NULL" : "")}"))},
            PRIMARY KEY (RecordId)
        );
        CREATE INDEX IX_Production_Project ON {TableName} (ProjectId, IsSimulated, EndedAtUtc);
        CREATE INDEX IX_Production_EndedAt ON {TableName} (EndedAtUtc);
        PRAGMA user_version = {FormatVersion};
        """;

    private static readonly string InsertSql =
        $"INSERT INTO {TableName} ({ColumnList}) VALUES ({string.Join(", ", Columns.Select(static column => "@" + column.Name))});";

    private readonly string _databasePath;

    public SqliteProductionStore(string? databasePath = null) =>
        _databasePath = Path.GetFullPath(string.IsNullOrWhiteSpace(databasePath) ? DefaultDatabasePath : databasePath);

    public static string DefaultDatabasePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Spiritual Pivot", "analytics", "production.db");

    public Task AppendAsync(ProductionRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        return Task.Run(() => Guard("写入", () => { Append(ProductionRow.From(record), cancellationToken); return 0; }), cancellationToken);
    }

    public Task<IReadOnlyList<ProductionRecord>> QueryAsync(ProductionQueryFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return Task.Run(() => Guard("读取", () => Query(filter, cancellationToken)), cancellationToken);
    }

    private void Append(ProductionRow row, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        using var connection = SqliteDatabase.OpenConnection(_databasePath, SqliteOpenMode.ReadWriteCreate);
        // 先认出是自己的库再改日志模式，两项须同时读。
        using (var check = connection.BeginTransaction(deferred: true)) IsInitialized(connection, check);
        // 事务内不能切换 WAL，且已是 WAL 时避免重复写头。
        var mode = connection.ExecuteScalar<string>("PRAGMA journal_mode;");
        if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            connection.Execute("PRAGMA journal_mode = WAL;");

        using var transaction = SqliteDatabase.BeginImmediateTransaction(connection);
        if (!IsInitialized(connection, transaction)) connection.Execute(CreateSchemaSql, transaction: transaction);
        var existing = connection.QueryFirstOrDefault<ProductionRow>(
            $"SELECT {ColumnList} FROM {TableName} WHERE RecordId = @RecordId;", new { row.RecordId }, transaction);
        if (existing is null) connection.Execute(InsertSql, row, transaction);
        else if (existing != row)
            throw new InvalidOperationException($"产能记录 {row.RecordId} 已存在，但内容不同，拒绝覆盖。");

        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    private IReadOnlyList<ProductionRecord> Query(ProductionQueryFilter filter, CancellationToken cancellationToken)
    {
        if (!File.Exists(_databasePath)) return [];
        using var connection = OpenForRead(_databasePath);
        using var transaction = connection.BeginTransaction(deferred: true);
        if (!IsInitialized(connection, transaction)) return [];

        var (sql, parameters) = BuildQuery(filter);
        var records = new List<ProductionRecord>();
        foreach (var row in connection.Query<ProductionRow>(sql, parameters, transaction, buffered: false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            records.Add(row.ToRecord());
        }

        return records.AsReadOnly();
    }

    private static SqliteConnection OpenForRead(string databasePath)
    {
        try
        {
            var rw = SqliteDatabase.OpenConnection(databasePath, SqliteOpenMode.ReadWrite);
            rw.Execute("PRAGMA query_only = ON;");
            return rw;
        }
        catch (SqliteException)
        {
            return SqliteDatabase.OpenConnection(databasePath, SqliteOpenMode.ReadOnly);
        }
    }

    private static (string Sql, DynamicParameters Parameters) BuildQuery(ProductionQueryFilter filter)
    {
        var sql = new StringBuilder($"SELECT {ColumnList} FROM {TableName} WHERE EndedAtUtc >= @From AND EndedAtUtc < @To");
        var parameters = new DynamicParameters();
        parameters.Add("From", filter.FromUtc.UtcTicks);
        parameters.Add("To", filter.ToUtc.UtcTicks);
        if (filter.ProjectId is { } project)
        {
            sql.Append(" AND ProjectId = @ProjectId");
            parameters.Add("ProjectId", project.ToString("D"));
        }

        if (filter.IsSimulated is { } simulated)
        {
            sql.Append(" AND IsSimulated = @IsSimulated");
            parameters.Add("IsSimulated", simulated ? 1 : 0);
        }

        sql.Append(" ORDER BY EndedAtUtc DESC, RecordId DESC;");
        return (sql.ToString(), parameters);
    }

    /// <summary>空库返回否，结构或版本不符则拒绝。</summary>
    private static bool IsInitialized(SqliteConnection connection, SqliteTransaction transaction)
    {
        var version = connection.ExecuteScalar<long>("PRAGMA user_version;", transaction: transaction);
        var actual = connection.Query<(string Name, string Type, long Required)>(
            """SELECT name, type, "notnull" FROM pragma_table_info(@TableName) ORDER BY cid;""", new { TableName }, transaction)
            .Select(static column => (column.Name, column.Type, column.Required != 0)).ToArray();
        if (version == 0 && actual.Length == 0)
        {
            var objectCount = connection.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master;", transaction: transaction);
            if (objectCount == 0) return false;
        }
        if (version == FormatVersion && actual.SequenceEqual(Columns)) return true;
        throw new InvalidDataException($"产能数据库版本或结构不受支持（版本 {version}）。");
    }

    private T Guard<T>(string action, Func<T> run)
    {
        try
        {
            return run();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Trace.TraceWarning("[SpiritualPivot] {0}产能记录失败：{1}，原因：{2}", action, _databasePath, ex.Message);
            if (ex is SqliteException { SqliteErrorCode: SqliteDatabase.CorruptErrorCode or SqliteDatabase.NotADatabaseErrorCode })
                throw new InvalidDataException("产能数据库文件已损坏。", ex);
            throw;
        }
    }
}
