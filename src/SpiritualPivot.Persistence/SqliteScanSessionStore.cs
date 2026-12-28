using System.Diagnostics;
using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Scanning;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>扫描会话独立 SQLite 文件存储。</summary>
public sealed class SqliteScanSessionStore : IScanSessionStore
{
    private const int FormatVersion = 2;
    private const int ControlGroupFormatVersion = 2;
    private const int SqliteBusyErrorCode = 5;
    private const string SessionsDirectorySuffix = ".scans";
    private const string SimulatedSessionsDirectorySuffix = ".sim-scans";
    private const string SessionFileExtension = ".scan.db";

    private const string CreateSchemaSql = """
        CREATE TABLE ScanSession (
            SessionId        TEXT NOT NULL PRIMARY KEY,
            ProjectId        TEXT NOT NULL,
            ScopeNodeId      TEXT NOT NULL,
            CreatedAt        TEXT NOT NULL,
            ControlGroupId   TEXT NULL,
            ControlGroupName TEXT NULL
        );
        CREATE TABLE ScanNodes (
            NodeId        TEXT NOT NULL PRIMARY KEY,
            ParentId      TEXT NULL,
            Type          INTEGER NOT NULL CHECK (Type BETWEEN 2 AND 10),
            Name          TEXT NOT NULL,
            Path          TEXT NOT NULL,
            Position      INTEGER NOT NULL CHECK (Position BETWEEN 1 AND 128),
            ExpectedCount INTEGER NOT NULL CHECK (ExpectedCount BETWEEN 1 AND 64),
            DfsOrder      INTEGER NOT NULL UNIQUE
        );
        CREATE TABLE ScanBarcodes (
            NodeId    TEXT NOT NULL REFERENCES ScanNodes(NodeId),
            SlotIndex INTEGER NOT NULL CHECK (SlotIndex >= 1),
            Value     TEXT NOT NULL CHECK (length(Value) > 0),
            ScannedAt TEXT NOT NULL,
            PRIMARY KEY (NodeId, SlotIndex),
            UNIQUE (Value)
        );
        """;

    private readonly SqliteConnection _connection;
    private readonly long _formatVersion;

    private SqliteScanSessionStore(string filePath, SqliteConnection connection, long formatVersion)
    {
        FilePath = filePath;
        _connection = connection;
        _formatVersion = formatVersion;
    }

    public string FilePath { get; }

    public static string GetSessionsDirectory(string projectDatabaseFilePath, bool simulated = false)
    {
        var fullPath = Path.GetFullPath(projectDatabaseFilePath);
        return Path.Combine(
            Path.GetDirectoryName(fullPath)!,
            Path.GetFileNameWithoutExtension(fullPath) +
            (simulated ? SimulatedSessionsDirectorySuffix : SessionsDirectorySuffix));
    }

    public static IReadOnlyList<string> ListSessionFiles(string projectDatabaseFilePath, bool simulated = false)
    {
        var directory = GetSessionsDirectory(projectDatabaseFilePath, simulated);
        return Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*" + SessionFileExtension)
                .OrderByDescending(static path => Path.GetFileName(path), StringComparer.Ordinal)
                .ToArray()
            : [];
    }

    /// <summary>查找控制组最新会话，被占用时返回 null。</summary>
    public static string? FindLatestSessionFile(string projectDatabaseFilePath, Guid controlGroupId, bool simulated = false)
    {
        var expected = controlGroupId.ToString("D");
        foreach (var path in ListSessionFiles(projectDatabaseFilePath, simulated))
        {
            try
            {
                using var connection = SqliteDatabase.OpenConnection(path, SqliteOpenMode.ReadOnly, defaultTimeout: 1, foreignKeys: true);
                if (connection.ExecuteScalar<long>("PRAGMA user_version;") < ControlGroupFormatVersion) continue;
                var groupId = connection.ExecuteScalar<string?>("SELECT ControlGroupId FROM ScanSession;");
                if (string.Equals(groupId, expected, StringComparison.Ordinal)) return path;
            }
            catch (SqliteException ex)
            {
                Trace.TraceWarning("[SpiritualPivot] 读取扫描会话失败：{0}，原因：{1}", path, ex.Message);
                return null;
            }
        }

        return null;
    }

    public static SqliteScanSessionStore Create(string projectDatabaseFilePath, ScanSession session, bool simulated = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.ScannedTotal > 0)
            throw new ArgumentException("新建扫描会话文件前不能已有已扫条码。", nameof(session));

        var directory = GetSessionsDirectory(projectDatabaseFilePath, simulated);
        Directory.CreateDirectory(directory);
        var filePath = Path.Combine(directory, session.SessionId.ToString("D") + SessionFileExtension);
        var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            WriteTempSession(tempPath, session);
            File.Move(tempPath, filePath, overwrite: false);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); }
                catch (Exception ex) { Trace.TraceWarning("[SpiritualPivot] 清理扫描临时文件失败：{0}，原因：{1}", tempPath, ex.Message); }
            }
        }

        return OpenStore(filePath);
    }

    public static (SqliteScanSessionStore Store, ScanSession Session) Open(string sessionFilePath)
    {
        var fullPath = Path.GetFullPath(sessionFilePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"未找到扫描会话文件：{fullPath}。", fullPath);

        var store = OpenStore(fullPath);
        try { return (store, Load(store._connection, store._formatVersion, fullPath)); }
        catch { store.Dispose(); throw; }
    }

    /// <summary>只读取会话内容，不占用文件。</summary>
    public static ScanSession ReadOnlySnapshot(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        try
        {
            using var connection = SqliteDatabase.OpenConnection(fullPath, SqliteOpenMode.ReadOnly, defaultTimeout: 1, foreignKeys: true);
            return Load(connection, ReadFormatVersion(connection), fullPath);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteDatabase.CorruptErrorCode or SqliteDatabase.NotADatabaseErrorCode)
        {
            throw new InvalidDataException($"扫描会话文件损坏或不是有效的 SQLite 数据库：{fullPath}。", ex);
        }
    }

    public void SaveBarcode(ScanSlot slot, string value, DateTimeOffset scannedAt)
    {
        using var transaction = _connection.BeginTransaction();
        _connection.Execute(
            "INSERT INTO ScanBarcodes (NodeId, SlotIndex, Value, ScannedAt) VALUES (@NodeId, @SlotIndex, @Value, @ScannedAt);",
            new { NodeId = slot.NodeId.ToString("D"), slot.SlotIndex, Value = value, ScannedAt = FormatTime(scannedAt) },
            transaction);
        transaction.Commit();
    }

    public void ClearNode(Guid nodeId)
    {
        using var transaction = _connection.BeginTransaction();
        _connection.Execute("DELETE FROM ScanBarcodes WHERE NodeId = @NodeId;",
            new { NodeId = nodeId.ToString("D") }, transaction);
        transaction.Commit();
    }

    public void Dispose() => _connection.Dispose();

    private static void WriteTempSession(string tempPath, ScanSession session)
    {
        using var connection = SqliteDatabase.OpenConnection(tempPath, SqliteOpenMode.ReadWriteCreate, defaultTimeout: 1, foreignKeys: true);
        using var transaction = connection.BeginTransaction();
        connection.Execute(CreateSchemaSql, transaction: transaction);
        connection.Execute(
            """
            INSERT INTO ScanSession (SessionId, ProjectId, ScopeNodeId, CreatedAt, ControlGroupId, ControlGroupName)
            VALUES (@SessionId, @ProjectId, @ScopeNodeId, @CreatedAt, @ControlGroupId, @ControlGroupName);
            """,
            new
            {
                SessionId = session.SessionId.ToString("D"),
                ProjectId = session.ProjectId.ToString("D"),
                ScopeNodeId = session.ScopeNodeId.ToString("D"),
                CreatedAt = FormatTime(session.CreatedAt),
                ControlGroupId = session.ControlGroupId?.ToString("D"),
                session.ControlGroupName
            }, transaction);
        connection.Execute(
            """
            INSERT INTO ScanNodes (NodeId, ParentId, Type, Name, Path, Position, ExpectedCount, DfsOrder)
            VALUES (@NodeId, @ParentId, @Type, @Name, @Path, @Position, @ExpectedCount, @DfsOrder);
            """,
            session.Nodes.Select(static node => new
            {
                NodeId = node.NodeId.ToString("D"),
                ParentId = node.ParentId?.ToString("D"),
                Type = (int)node.Type,
                node.Name,
                node.Path,
                node.Position,
                node.ExpectedCount,
                node.DfsOrder
            }), transaction);
        connection.Execute($"PRAGMA user_version = {FormatVersion};", transaction: transaction);
        transaction.Commit();
    }

    private static SqliteScanSessionStore OpenStore(string filePath)
    {
        var connection = SqliteDatabase.OpenConnection(filePath, SqliteOpenMode.ReadWrite, defaultTimeout: 1, foreignKeys: true);
        try
        {
            connection.Execute("PRAGMA locking_mode = EXCLUSIVE; PRAGMA synchronous = FULL;");
            connection.Execute("BEGIN EXCLUSIVE; COMMIT;");
            return new SqliteScanSessionStore(filePath, connection, ReadFormatVersion(connection));
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteBusyErrorCode)
        {
            connection.Dispose();
            throw new IOException($"扫描会话正被其他程序使用：{filePath}。", ex);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteDatabase.CorruptErrorCode or SqliteDatabase.NotADatabaseErrorCode)
        {
            connection.Dispose();
            throw new InvalidDataException($"扫描会话文件损坏或不是有效的 SQLite 数据库：{filePath}。", ex);
        }
        catch { connection.Dispose(); throw; }
    }

    private static long ReadFormatVersion(SqliteConnection connection)
    {
        var version = connection.ExecuteScalar<long>("PRAGMA user_version;");
        return version is >= 1 and <= FormatVersion
            ? version
            : throw new InvalidDataException($"不支持的扫描会话文件格式版本：{version}（支持 1 到 {FormatVersion}）。");
    }

    private static ScanSession Load(SqliteConnection connection, long formatVersion, string filePath)
    {
        try
        {
            var header = connection.QuerySingle<SessionRow>(formatVersion >= ControlGroupFormatVersion
                ? "SELECT SessionId, ProjectId, ScopeNodeId, CreatedAt, ControlGroupId, ControlGroupName FROM ScanSession;"
                : "SELECT SessionId, ProjectId, ScopeNodeId, CreatedAt FROM ScanSession;");
            var nodes = connection.Query<NodeRow>(
                    "SELECT NodeId, ParentId, Type, Name, Path, Position, ExpectedCount, DfsOrder FROM ScanNodes;")
                .Select(static row => new NodeScanContext(
                    ParseGuid(row.NodeId), row.ParentId is null ? null : ParseGuid(row.ParentId),
                    (NodeType)row.Type, row.Name, row.Path, row.Position, row.ExpectedCount, row.DfsOrder));
            var barcodes = connection.Query<BarcodeRow>(
                    "SELECT NodeId, SlotIndex, Value FROM ScanBarcodes ORDER BY ScannedAt;")
                .Select(static row => (ParseGuid(row.NodeId), row.SlotIndex, row.Value));

            return ScanSession.Restore(
                ParseGuid(header.SessionId), ParseGuid(header.ProjectId), ParseGuid(header.ScopeNodeId),
                DateTimeOffset.ParseExact(header.CreatedAt, "O", CultureInfo.InvariantCulture),
                nodes, barcodes,
                header.ControlGroupId is null ? null : ParseGuid(header.ControlGroupId),
                header.ControlGroupName);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or KeyNotFoundException or SqliteException)
        {
            throw new InvalidDataException($"扫描会话文件损坏或内容非法：{filePath}。{ex.Message}", ex);
        }
    }

    private static string FormatTime(DateTimeOffset time) =>
        time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static Guid ParseGuid(string text) =>
        Guid.TryParseExact(text, "D", out var id) ? id : throw new FormatException($"非法的 UUID：\"{text}\"。");

    private sealed class SessionRow
    {
        public string SessionId { get; init; } = string.Empty;
        public string ProjectId { get; init; } = string.Empty;
        public string ScopeNodeId { get; init; } = string.Empty;
        public string CreatedAt { get; init; } = string.Empty;
        public string? ControlGroupId { get; init; }
        public string? ControlGroupName { get; init; }
    }

    private sealed class NodeRow
    {
        public string NodeId { get; init; } = string.Empty;
        public string? ParentId { get; init; }
        public int Type { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Path { get; init; } = string.Empty;
        public int Position { get; init; }
        public int ExpectedCount { get; init; }
        public int DfsOrder { get; init; }
    }

    private sealed class BarcodeRow
    {
        public string NodeId { get; init; } = string.Empty;
        public int SlotIndex { get; init; }
        public string Value { get; init; } = string.Empty;
    }
}
