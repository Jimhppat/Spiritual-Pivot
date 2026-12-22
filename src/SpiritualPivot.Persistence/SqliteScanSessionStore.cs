using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Scanning;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>
/// 扫描会话文件：每次扫描作业一个独立 SQLite 文件（&lt;项目名&gt;.scans/&lt;SessionId&gt;.scan.db，仿真为 .sim-scans）。
/// 打开期间持有独占长连接（locking_mode=EXCLUSIVE），每次扫描一个短事务，断电后要么完整写入要么不存在。
/// </summary>
public sealed class SqliteScanSessionStore : IScanSessionStore
{
    // 版本 2 在会话头记录所属控制组；版本 1 的文件仍可打开，按普通会话恢复。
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
            Type          INTEGER NOT NULL CHECK (Type BETWEEN 2 AND 6),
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

    /// <summary>
    /// 项目对应的扫描会话目录：与项目数据库同目录的“&lt;项目名&gt;.scans”。
    /// 仿真另用“&lt;项目名&gt;.sim-scans”，仿真条码不会混入实机记录，也不会被实机续扫。
    /// </summary>
    public static string GetSessionsDirectory(string projectDatabaseFilePath, bool simulated = false)
    {
        var fullPath = Path.GetFullPath(projectDatabaseFilePath);
        return Path.Combine(
            Path.GetDirectoryName(fullPath)!,
            Path.GetFileNameWithoutExtension(fullPath) +
            (simulated ? SimulatedSessionsDirectorySuffix : SessionsDirectorySuffix));
    }

    /// <summary>
    /// 列出项目的全部会话文件，最新的在前（文件名为 UUID v7，天然按时间排序）。
    /// </summary>
    public static IReadOnlyList<string> ListSessionFiles(string projectDatabaseFilePath, bool simulated = false)
    {
        var directory = GetSessionsDirectory(projectDatabaseFilePath, simulated);
        return Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*" + SessionFileExtension)
                .OrderByDescending(static path => Path.GetFileName(path), StringComparer.Ordinal)
                .ToArray()
            : [];
    }

    /// <summary>
    /// 找到该控制组最近一次的会话文件，没有时返回 null。
    /// 遇到正被其他程序独占或无法读取的较新文件时也返回 null：它可能就是该组最近一次会话，不能越过它去续扫更早的会话。
    /// </summary>
    public static string? FindLatestSessionFile(string projectDatabaseFilePath, Guid controlGroupId, bool simulated = false)
    {
        var expected = controlGroupId.ToString("D");
        foreach (var path in ListSessionFiles(projectDatabaseFilePath, simulated))
        {
            try
            {
                using var connection = OpenConnection(path, SqliteOpenMode.ReadOnly);
                if (connection.ExecuteScalar<long>("PRAGMA user_version;") < ControlGroupFormatVersion) continue;
                var groupId = connection.ExecuteScalar<string?>("SELECT ControlGroupId FROM ScanSession;");
                if (string.Equals(groupId, expected, StringComparison.Ordinal)) return path;
            }
            catch (SqliteException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>
    /// 为新会话创建文件：先写入临时文件，冻结配置写完后再发布为正式文件，随后以独占方式打开。
    /// </summary>
    public static SqliteScanSessionStore Create(string projectDatabaseFilePath, ScanSession session, bool simulated = false)
    {
        ArgumentNullException.ThrowIfNull(session);

        var directory = GetSessionsDirectory(projectDatabaseFilePath, simulated);
        Directory.CreateDirectory(directory);
        var filePath = Path.Combine(directory, session.SessionId.ToString("D") + SessionFileExtension);
        var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            using (var connection = OpenConnection(tempPath, SqliteOpenMode.ReadWriteCreate))
            using (var transaction = connection.BeginTransaction())
            {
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
                    },
                    transaction);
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
                    }),
                    transaction);
                connection.Execute($"PRAGMA user_version = {FormatVersion};", transaction: transaction);
                transaction.Commit();
            }

            File.Move(tempPath, filePath, overwrite: false);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }

        return OpenStore(filePath);
    }

    /// <summary>
    /// 打开已有会话文件并恢复会话，用于续扫。
    /// </summary>
    public static (SqliteScanSessionStore Store, ScanSession Session) Open(string sessionFilePath)
    {
        var fullPath = Path.GetFullPath(sessionFilePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"未找到扫描会话文件：{fullPath}。", fullPath);
        }

        var store = OpenStore(fullPath);
        try
        {
            return (store, store.Load());
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    public void SaveBarcode(ScanSlot slot, string value, DateTimeOffset scannedAt)
    {
        using var transaction = _connection.BeginTransaction();
        _connection.Execute(
            "INSERT INTO ScanBarcodes (NodeId, SlotIndex, Value, ScannedAt) VALUES (@NodeId, @SlotIndex, @Value, @ScannedAt);",
            new
            {
                NodeId = slot.NodeId.ToString("D"),
                slot.SlotIndex,
                Value = value,
                ScannedAt = FormatTime(scannedAt)
            },
            transaction);
        transaction.Commit();
    }

    public void ClearNode(Guid nodeId)
    {
        using var transaction = _connection.BeginTransaction();
        _connection.Execute(
            "DELETE FROM ScanBarcodes WHERE NodeId = @NodeId;",
            new { NodeId = nodeId.ToString("D") },
            transaction);
        transaction.Commit();
    }

    public void Dispose() => _connection.Dispose();

    private static SqliteScanSessionStore OpenStore(string filePath)
    {
        var connection = OpenConnection(filePath, SqliteOpenMode.ReadWrite);
        try
        {
            // 独占锁在首次写事务时获取并一直持有到连接关闭，防止两个程序同时写同一会话。
            connection.Execute("PRAGMA locking_mode = EXCLUSIVE; PRAGMA synchronous = FULL;");
            connection.Execute("BEGIN EXCLUSIVE; COMMIT;");

            var version = connection.ExecuteScalar<long>("PRAGMA user_version;");
            if (version is < 1 or > FormatVersion)
            {
                throw new InvalidDataException($"不支持的扫描会话文件格式版本：{version}（支持 1 到 {FormatVersion}）。");
            }

            return new SqliteScanSessionStore(filePath, connection, version);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteBusyErrorCode)
        {
            connection.Dispose();
            throw new IOException($"扫描会话正被其他程序使用：{filePath}。", ex);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static SqliteConnection OpenConnection(string filePath, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Mode = mode,
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = 1
        }.ConnectionString);
        connection.Open();
        return connection;
    }

    private ScanSession Load()
    {
        try
        {
            var header = _connection.QuerySingle<SessionRow>(_formatVersion >= ControlGroupFormatVersion
                ? "SELECT SessionId, ProjectId, ScopeNodeId, CreatedAt, ControlGroupId, ControlGroupName FROM ScanSession;"
                : "SELECT SessionId, ProjectId, ScopeNodeId, CreatedAt FROM ScanSession;");
            var nodes = _connection.Query<NodeRow>(
                    "SELECT NodeId, ParentId, Type, Name, Path, Position, ExpectedCount, DfsOrder FROM ScanNodes;")
                .Select(static row => new NodeScanContext(
                    ParseGuid(row.NodeId),
                    row.ParentId is null ? null : ParseGuid(row.ParentId),
                    (NodeType)row.Type,
                    row.Name,
                    row.Path,
                    row.Position,
                    row.ExpectedCount,
                    row.DfsOrder));
            var barcodes = _connection.Query<BarcodeRow>(
                    "SELECT NodeId, SlotIndex, Value FROM ScanBarcodes ORDER BY ScannedAt;")
                .Select(static row => (ParseGuid(row.NodeId), row.SlotIndex, row.Value));

            return ScanSession.Restore(
                ParseGuid(header.SessionId),
                ParseGuid(header.ProjectId),
                ParseGuid(header.ScopeNodeId),
                DateTimeOffset.ParseExact(header.CreatedAt, "O", CultureInfo.InvariantCulture),
                nodes,
                barcodes,
                header.ControlGroupId is null ? null : ParseGuid(header.ControlGroupId),
                header.ControlGroupName);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or SqliteException)
        {
            throw new InvalidDataException($"扫描会话文件损坏或内容非法：{FilePath}。{ex.Message}", ex);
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
