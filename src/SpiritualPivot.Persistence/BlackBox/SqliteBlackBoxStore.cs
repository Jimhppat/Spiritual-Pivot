using System.Diagnostics;
using System.Globalization;
using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Persistence.BlackBox;

/// <summary>按 UTC 日期分库的只追加黑匣子 SQLite 存储。</summary>
public sealed class SqliteBlackBoxStore : IBlackBoxSink, IBlackBoxQuery
{
    private const int FormatVersion = 1;
    private const string FileSuffix = ".bb.db";

    private const string CreateSchemaSql = """
        CREATE TABLE IF NOT EXISTS BlackBoxEvents (
            RunId       TEXT NOT NULL,
            Sequence    INTEGER NOT NULL,
            UtcAt       TEXT NOT NULL,
            MonoTicks   INTEGER NOT NULL,
            IsSimulated INTEGER NOT NULL,
            ProjectId   TEXT NULL,
            Category    INTEGER NOT NULL,
            Severity    INTEGER NOT NULL,
            Action      TEXT NOT NULL,
            TargetId    TEXT NULL,
            TargetName  TEXT NULL,
            Summary     TEXT NOT NULL,
            DetailJson  TEXT NULL,
            PRIMARY KEY (RunId, Sequence)
        );
        CREATE INDEX IF NOT EXISTS IX_BlackBox_UtcAt ON BlackBoxEvents (UtcAt);
        CREATE INDEX IF NOT EXISTS IX_BlackBox_Project ON BlackBoxEvents (ProjectId, UtcAt);
        CREATE INDEX IF NOT EXISTS IX_BlackBox_Target ON BlackBoxEvents (TargetId, UtcAt);
        """;

    private const string InsertEventSql = """
        INSERT OR IGNORE INTO BlackBoxEvents (
            RunId, Sequence, UtcAt, MonoTicks, IsSimulated, ProjectId,
            Category, Severity, Action, TargetId, TargetName, Summary, DetailJson)
        VALUES (
            @RunId, @Sequence, @UtcAt, @MonoTicks, @IsSimulated, @ProjectId,
            @Category, @Severity, @Action, @TargetId, @TargetName, @Summary, @DetailJson);
        """;

    private readonly string _directory;
    private readonly Lock _writerGate = new();
    private string? _activeDate;
    private SqliteConnection? _writer;
    private bool _disposed;

    public SqliteBlackBoxStore(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("黑匣子目录不能为空。", nameof(directory));
        _directory = Path.GetFullPath(directory);
    }

    public static string DefaultDirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Spiritual Pivot", "blackbox");

    public string DirectoryPath => _directory;

    public ValueTask AppendBatchAsync(IReadOnlyList<BlackBoxEvent> events, CancellationToken cancellationToken = default)
    {
        if (events.Count == 0) return default;
        cancellationToken.ThrowIfCancellationRequested();

        lock (_writerGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Directory.CreateDirectory(_directory);
            foreach (var dayGroup in events.GroupBy(static e => FormatDate(e.UtcAt)))
                WriteDayBatchLocked(dayGroup.Key, dayGroup);
        }

        return default;
    }

    public Task<IReadOnlyList<BlackBoxEvent>> QueryAsync(
        BlackBoxQueryFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.Limit <= 0) return Task.FromResult<IReadOnlyList<BlackBoxEvent>>([]);
        return Task.Run(() => QueryCore(filter, cancellationToken), cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        lock (_writerGate)
        {
            if (_disposed) return default;
            _disposed = true;
            _writer?.Dispose();
            _writer = null;
            _activeDate = null;
        }

        return default;
    }

    private void WriteDayBatchLocked(string dateKey, IEnumerable<BlackBoxEvent> batch)
    {
        var connection = EnsureWriterLocked(dateKey);
        using var transaction = SqliteDatabase.BeginImmediateTransaction(connection);
        connection.Execute(InsertEventSql, batch.Select(static e => new
        {
            RunId = e.RunId.ToString("D"),
            e.Sequence,
            UtcAt = e.UtcAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            e.MonoTicks,
            IsSimulated = e.IsSimulated ? 1 : 0,
            ProjectId = e.ProjectId?.ToString("D"),
            Category = (int)e.Category,
            Severity = (int)e.Severity,
            e.Action,
            TargetId = e.TargetId?.ToString("D"),
            e.TargetName,
            e.Summary,
            e.DetailJson
        }), transaction);
        transaction.Commit();
    }

    private SqliteConnection EnsureWriterLocked(string dateKey)
    {
        if (_writer is not null && string.Equals(_activeDate, dateKey, StringComparison.Ordinal))
            return _writer;

        _writer?.Dispose();
        _writer = null;
        _activeDate = null;

        var path = Path.Combine(_directory, dateKey + FileSuffix);
        var connection = SqliteDatabase.OpenConnection(path, SqliteOpenMode.ReadWriteCreate, defaultTimeout: 3, foreignKeys: false);
        try
        {
            var version = connection.ExecuteScalar<long>("PRAGMA user_version;");
            if (version > FormatVersion)
                throw new InvalidDataException($"不支持的黑匣子库格式版本：{version}（支持最高 {FormatVersion}）。");
            connection.Execute("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");
            connection.Execute(CreateSchemaSql);
            if (version < FormatVersion) connection.Execute($"PRAGMA user_version = {FormatVersion};");
            _writer = connection;
            _activeDate = dateKey;
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private IReadOnlyList<BlackBoxEvent> QueryCore(BlackBoxQueryFilter filter, CancellationToken ct)
    {
        if (!Directory.Exists(_directory)) return [];

        var files = ListMatchingFiles(filter.FromUtc, filter.ToUtc);
        if (filter.NewestFirst) Array.Reverse(files);
        var (sql, parameters) = BuildQuerySql(filter);
        var results = new List<BlackBoxEvent>();

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = filter.Limit - results.Count;
            if (remaining <= 0) break;

            parameters.Add("Limit", remaining);
            try
            {
                using var connection = SqliteDatabase.OpenConnection(file, SqliteOpenMode.ReadOnly, defaultTimeout: 3, foreignKeys: false);
                if (!SqliteDatabase.TableExists(connection, null, "BlackBoxEvents")) continue;
                var rows = connection.Query<EventRow>(sql, parameters);
                foreach (var row in rows) results.Add(ToEvent(row));
            }
            catch (Exception ex) when (ex is SqliteException or IOException or FormatException)
            {
                Trace.TraceWarning("[SpiritualPivot] 读取黑匣子库失败，已跳过：{0}，原因：{1}", file, ex.Message);
            }
        }

        return Array.AsReadOnly(results.ToArray());
    }

    private string[] ListMatchingFiles(DateTimeOffset? fromUtc, DateTimeOffset? toUtc)
    {
        var fromKey = fromUtc is { } from ? FormatDate(from) : null;
        var toKey = toUtc is { } to ? FormatDate(to) : null;

        return Directory.GetFiles(_directory, "*" + FileSuffix)
            .OrderBy(static path => Path.GetFileName(path), StringComparer.Ordinal)
            .Where(path =>
            {
                var name = Path.GetFileName(path);
                var key = name[..^FileSuffix.Length];
                if (!DateOnly.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    return false;
                if (fromKey is not null && string.CompareOrdinal(key, fromKey) < 0) return false;
                if (toKey is not null && string.CompareOrdinal(key, toKey) > 0) return false;
                return true;
            }).ToArray();
    }

    private static (string Sql, DynamicParameters Params) BuildQuerySql(BlackBoxQueryFilter filter)
    {
        var sql = new StringBuilder("""
            SELECT RunId, Sequence, UtcAt, MonoTicks, IsSimulated, ProjectId,
                   Category, Severity, Action, TargetId, TargetName, Summary, DetailJson
            FROM BlackBoxEvents WHERE 1 = 1
            """);
        var p = new DynamicParameters();
        if (filter.FromUtc is { } from) { sql.Append(" AND UtcAt >= @FromUtc"); p.Add("FromUtc", from.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)); }
        if (filter.ToUtc is { } to) { sql.Append(" AND UtcAt <= @ToUtc"); p.Add("ToUtc", to.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)); }
        if (filter.ProjectId is { } pid) { sql.Append(" AND ProjectId = @ProjectId"); p.Add("ProjectId", pid.ToString("D")); }
        if (filter.TargetId is { } tid) { sql.Append(" AND TargetId = @TargetId"); p.Add("TargetId", tid.ToString("D")); }
        if (filter.Category is { } cat) { sql.Append(" AND Category = @Category"); p.Add("Category", (int)cat); }
        if (filter.MinSeverity is { } sev) { sql.Append(" AND Severity >= @MinSeverity"); p.Add("MinSeverity", (int)sev); }
        if (filter.IsSimulated is { } sim) { sql.Append(" AND IsSimulated = @IsSimulated"); p.Add("IsSimulated", sim ? 1 : 0); }
        if (!string.IsNullOrWhiteSpace(filter.Keyword))
        {
            var escaped = filter.Keyword.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
            sql.Append(@" AND (Summary LIKE @Keyword ESCAPE '\' OR Action LIKE @Keyword ESCAPE '\' OR TargetName LIKE @Keyword ESCAPE '\')");
            p.Add("Keyword", $"%{escaped}%");
        }
        var order = filter.NewestFirst ? "DESC" : "ASC";
        sql.Append($" ORDER BY UtcAt {order}, RunId {order}, Sequence {order} LIMIT @Limit;");
        return (sql.ToString(), p);
    }

    private static BlackBoxEvent ToEvent(EventRow row) => new(
        row.Sequence,
        Guid.ParseExact(row.RunId, "D"),
        DateTimeOffset.ParseExact(row.UtcAt, "O", CultureInfo.InvariantCulture),
        row.MonoTicks,
        row.IsSimulated != 0,
        row.ProjectId is null ? null : Guid.ParseExact(row.ProjectId, "D"),
        (BlackBoxCategory)row.Category,
        (BlackBoxSeverity)row.Severity,
        row.Action,
        row.Summary,
        row.TargetId is null ? null : Guid.ParseExact(row.TargetId, "D"),
        row.TargetName,
        row.DetailJson);

    private static string FormatDate(DateTimeOffset utcAt) =>
        utcAt.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed class EventRow
    {
        public string RunId { get; init; } = string.Empty;
        public long Sequence { get; init; }
        public string UtcAt { get; init; } = string.Empty;
        public long MonoTicks { get; init; }
        public int IsSimulated { get; init; }
        public string? ProjectId { get; init; }
        public int Category { get; init; }
        public int Severity { get; init; }
        public string Action { get; init; } = string.Empty;
        public string? TargetId { get; init; }
        public string? TargetName { get; init; }
        public string Summary { get; init; } = string.Empty;
        public string? DetailJson { get; init; }
    }
}
