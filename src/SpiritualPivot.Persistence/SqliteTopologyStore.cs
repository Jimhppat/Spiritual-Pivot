using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>
/// 负责 SQLite 单表拓扑结构初始化、表结构与约束校验及基于 Dapper 的参数化数据访问。
/// </summary>
internal static class SqliteTopologyStore
{
    private const int SqliteCorruptErrorCode = 11;
    private const int SqliteNotADatabaseErrorCode = 26;

    private const string TableName = "TopologyNodes";
    private const string SettingsTableName = "ProjectSettings";
    private const string SiblingNameUniqueIndex = "UX_TopologyNodes_ParentId_Name";
    private const string SingleRootUniqueIndex = "UX_TopologyNodes_SingleRoot";

    private sealed record ColumnDefinition(string Name, string Type, bool NotNull = true, bool PrimaryKey = false);

    internal sealed record SchemaError(string Message, string Details = "")
    {
        public InvalidDataException ToException() => new(Message + Details);
    }

    private static readonly ColumnDefinition[] ExpectedColumns =
    [
        new(nameof(TopologyNodeRow.Id), "TEXT", PrimaryKey: true),
        new(nameof(TopologyNodeRow.ParentId), "TEXT", NotNull: false),
        new(nameof(TopologyNodeRow.Type), "INTEGER"),
        new(nameof(TopologyNodeRow.Name), "TEXT"),
        new(nameof(TopologyNodeRow.BarcodeCount), "INTEGER")
    ];

    // 注意：Name 字段使用 SQLite 默认 BINARY 排序规则（区分大小写的 Ordinal 比较），与 Kernel 保持一致。
    private const string CreateSchemaSql = """
        CREATE TABLE TopologyNodes (
            Id TEXT NOT NULL PRIMARY KEY,
            ParentId TEXT NULL,
            Type INTEGER NOT NULL,
            Name TEXT NOT NULL,
            BarcodeCount INTEGER NOT NULL DEFAULT 0,
            FOREIGN KEY (ParentId) REFERENCES TopologyNodes(Id) ON DELETE CASCADE,
            CHECK (length(trim(Id)) > 0),
            CHECK (length(trim(Name)) > 0),
            CHECK (Type IN (1, 2, 3, 4, 5, 6)),
            CHECK ((Type = 1 AND ParentId IS NULL) OR (Type <> 1 AND ParentId IS NOT NULL)),
            CHECK (ParentId IS NULL OR ParentId <> Id),
            CHECK (BarcodeCount BETWEEN 0 AND 64),
            CHECK (Type <> 1 OR BarcodeCount = 0)
        );

        CREATE INDEX IX_TopologyNodes_ParentId
            ON TopologyNodes (ParentId);

        CREATE UNIQUE INDEX UX_TopologyNodes_ParentId_Name
            ON TopologyNodes (ParentId, Name)
            WHERE ParentId IS NOT NULL;

        CREATE UNIQUE INDEX UX_TopologyNodes_SingleRoot
            ON TopologyNodes (Type)
            WHERE ParentId IS NULL;
        """;

    private const string CreateSettingsSchemaSql = """
        CREATE TABLE IF NOT EXISTS ProjectSettings (
            ProjectId TEXT NOT NULL PRIMARY KEY,
            CabinetDefaultCount INTEGER NOT NULL DEFAULT 0,
            LayerDefaultCount INTEGER NOT NULL DEFAULT 0,
            SlotDefaultCount INTEGER NOT NULL DEFAULT 0,
            FixtureDefaultCount INTEGER NOT NULL DEFAULT 0,
            ProductPositionDefaultCount INTEGER NOT NULL DEFAULT 0,
            FOREIGN KEY (ProjectId) REFERENCES TopologyNodes(Id) ON DELETE CASCADE,
            CHECK (CabinetDefaultCount BETWEEN 0 AND 64),
            CHECK (LayerDefaultCount BETWEEN 0 AND 64),
            CHECK (SlotDefaultCount BETWEEN 0 AND 64),
            CHECK (FixtureDefaultCount BETWEEN 0 AND 64),
            CHECK (ProductPositionDefaultCount BETWEEN 0 AND 64)
        );
        """;

    private const string InsertNodeSql = """
        INSERT INTO TopologyNodes (Id, ParentId, Type, Name, BarcodeCount)
        VALUES (@Id, @ParentId, @Type, @Name, @BarcodeCount);
        """;

    private const string UpdateNodeNameSql = """
        UPDATE TopologyNodes
        SET Name = @Name
        WHERE Id = @Id;
        """;

    private const string DeleteNodeSql = """
        DELETE FROM TopologyNodes
        WHERE Id = @Id;
        """;

    private const string SelectAllNodesSql = """
        SELECT Id, ParentId, Type, Name, BarcodeCount
        FROM TopologyNodes;
        """;

    static SqliteTopologyStore()
    {
        // 移除 Dapper 内置 Guid 映射，确保 Microsoft.Data.Sqlite 始终通过自定义处理器以统一小写 "D" 格式读写。
        SqlMapper.RemoveTypeMap(typeof(Guid));
        SqlMapper.RemoveTypeMap(typeof(Guid?));
        SqlMapper.AddTypeHandler(new SqliteGuidTypeHandler());
    }

    /// <summary>
    /// 打开 SQLite 连接并显式启用外键约束；关闭连接池以确保连接释放后立即解除文件占用。
    /// </summary>
    public static SqliteConnection OpenConnection(string databaseFilePath, SqliteOpenMode mode)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFilePath,
            Mode = mode,
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = 3
        };

        var connection = new SqliteConnection(builder.ConnectionString);
        try
        {
            connection.Open();
            connection.Execute("PRAGMA foreign_keys = ON;");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 开启 SQLite IMMEDIATE 事务，在读取基线与写入前立即获取跨进程写锁（超时由连接 DefaultTimeout 约束）。
    /// </summary>
    public static SqliteTransaction BeginImmediateTransaction(SqliteConnection connection) =>
        connection.BeginTransaction(IsolationLevel.Unspecified, deferred: false);

    public static void InitializeDatabase(
        SqliteConnection connection,
        SqliteTransaction transaction,
        TopologyTree tree,
        BarcodeDefaultProfile? barcodeDefaults = null)
    {
        connection.Execute(CreateSchemaSql, transaction: transaction);
        connection.Execute(CreateSettingsSchemaSql, transaction: transaction);

        // 按层级广度优先顺序插入，保证父节点总是先于子节点写入以满足外键约束。
        var queue = new Queue<TopologyNode>();
        queue.Enqueue(tree.Root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            InsertNode(connection, transaction, current);
            foreach (var child in tree.GetChildren(current.Id))
            {
                queue.Enqueue(child);
            }
        }

        UpsertBarcodeDefaults(connection, transaction, tree.Root.Id, barcodeDefaults ?? BarcodeDefaultProfile.Empty);
    }

    public static BarcodeDefaultProfile LoadBarcodeDefaults(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid projectId)
    {
        var tableExists = connection.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @TableName;",
            new { TableName = SettingsTableName },
            transaction);
        if (tableExists != 1) return BarcodeDefaultProfile.Empty;

        var row = connection.QuerySingleOrDefault<BarcodeDefaultsRow>(
            """
            SELECT ProjectId, CabinetDefaultCount, LayerDefaultCount, SlotDefaultCount,
                   FixtureDefaultCount, ProductPositionDefaultCount
            FROM ProjectSettings
            WHERE ProjectId = @ProjectId;
            """,
            new { ProjectId = projectId },
            transaction);
        if (row is null) return BarcodeDefaultProfile.Empty;

        try
        {
            var profile = new BarcodeDefaultProfile(
                row.CabinetDefaultCount,
                row.LayerDefaultCount,
                row.SlotDefaultCount,
                row.FixtureDefaultCount,
                row.ProductPositionDefaultCount);
            profile.Validate();
            return profile;
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException("项目默认条码数量配置非法。", ex);
        }
    }

    public static void UpsertBarcodeDefaults(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid projectId,
        BarcodeDefaultProfile barcodeDefaults)
    {
        ArgumentNullException.ThrowIfNull(barcodeDefaults);
        barcodeDefaults.Validate();
        connection.Execute(CreateSettingsSchemaSql, transaction: transaction);
        connection.Execute(
            """
            INSERT INTO ProjectSettings (
                ProjectId, CabinetDefaultCount, LayerDefaultCount, SlotDefaultCount,
                FixtureDefaultCount, ProductPositionDefaultCount)
            VALUES (
                @ProjectId, @CabinetDefaultCount, @LayerDefaultCount, @SlotDefaultCount,
                @FixtureDefaultCount, @ProductPositionDefaultCount)
            ON CONFLICT(ProjectId) DO UPDATE SET
                CabinetDefaultCount = excluded.CabinetDefaultCount,
                LayerDefaultCount = excluded.LayerDefaultCount,
                SlotDefaultCount = excluded.SlotDefaultCount,
                FixtureDefaultCount = excluded.FixtureDefaultCount,
                ProductPositionDefaultCount = excluded.ProductPositionDefaultCount;
            """,
            new
            {
                ProjectId = projectId,
                CabinetDefaultCount = barcodeDefaults.CabinetCount,
                LayerDefaultCount = barcodeDefaults.LayerCount,
                SlotDefaultCount = barcodeDefaults.SlotCount,
                FixtureDefaultCount = barcodeDefaults.FixtureCount,
                ProductPositionDefaultCount = barcodeDefaults.ProductPositionCount
            },
            transaction);
    }

    public static void InsertNode(
        SqliteConnection connection,
        SqliteTransaction transaction,
        TopologyNode node)
    {
        connection.Execute(
            InsertNodeSql,
            new
            {
                node.Id,
                node.ParentId,
                Type = (int)node.Type,
                node.Name,
                node.BarcodeCount
            },
            transaction);
    }

    public static void UpdateNodeName(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid nodeId,
        string normalizedName)
    {
        var affected = connection.Execute(
            UpdateNodeNameSql,
            new { Id = nodeId, Name = normalizedName },
            transaction);

        if (affected != 1)
        {
            throw new InvalidOperationException($"更新节点名称失败，数据库中未找到目标节点：{nodeId:D}。");
        }
    }

    public static void DeleteNode(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid nodeId)
    {
        var affected = connection.Execute(
            DeleteNodeSql,
            new { Id = nodeId },
            transaction);

        if (affected != 1)
        {
            throw new InvalidOperationException($"删除节点失败，数据库中未找到目标节点：{nodeId:D}。");
        }
    }

    public static void ReplaceAllNodes(
        SqliteConnection connection,
        SqliteTransaction transaction,
        TopologyTree tree)
    {
        connection.Execute("DELETE FROM TopologyNodes;", transaction: transaction);

        // 按层级广度优先顺序插入，保证父节点总是先于子节点写入以满足外键约束。
        var queue = new Queue<TopologyNode>();
        queue.Enqueue(tree.Root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            InsertNode(connection, transaction, current);

            foreach (var child in tree.GetChildren(current.Id))
            {
                queue.Enqueue(child);
            }
        }
    }

    /// <summary>
    /// 校验数据库结构合法性并加载全部拓扑节点，识别非法表结构、外键破坏或损坏的节点记录。
    /// </summary>
    public static List<TopologyNode>? TryLoadNodes(string databaseFilePath, out SchemaError? error)
    {
        try
        {
            using var connection = OpenConnection(databaseFilePath, SqliteOpenMode.ReadOnly);
            return TryLoadNodes(connection, transaction: null, databaseFilePath, out error);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteCorruptErrorCode or SqliteNotADatabaseErrorCode)
        {
            throw new InvalidDataException($"项目数据库文件损坏或不是有效的 SQLite 数据库：{databaseFilePath}。", ex);
        }
    }

    /// <summary>
    /// 在已有连接与可选事务上下文中校验数据库结构并加载全部拓扑节点，供打开加载与写入前基线核对复用。
    /// </summary>
    public static List<TopologyNode> LoadNodes(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string databaseFilePath) =>
        TryLoadNodes(connection, transaction, databaseFilePath, out var error) ?? throw error!.ToException();

    private static List<TopologyNode>? TryLoadNodes(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string databaseFilePath,
        out SchemaError? error)
    {
        try
        {
            error = GetSchemaError(connection, transaction);
            if (error is not null) return null;

            var rows = connection.Query<TopologyNodeRow>(SelectAllNodesSql, transaction: transaction);
            var nodes = new List<TopologyNode>();

            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.Name) ||
                    !TopologyTree.NameComparer.Equals(row.Name, row.Name.Trim()))
                {
                    throw new InvalidDataException($"数据库中节点 {row.Id:D} 的名称为空或包含未清理空白。");
                }

                var nodeType = (NodeType)row.Type;
                if (!Enum.IsDefined(nodeType))
                {
                    throw new InvalidDataException($"数据库中节点 {row.Id:D} 的类型值非法：{row.Type}。");
                }

                try
                {
                    nodes.Add(new TopologyNode(row.Id, row.Name, nodeType, row.ParentId, row.BarcodeCount));
                }
                catch (ArgumentException ex)
                {
                    throw new InvalidDataException($"数据库中节点 {row.Id:D} 的记录违反节点模型或 UUID v7 约束。", ex);
                }
            }

            return nodes;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteCorruptErrorCode or SqliteNotADatabaseErrorCode)
        {
            throw new InvalidDataException($"项目数据库文件损坏或不是有效的 SQLite 数据库：{databaseFilePath}。", ex);
        }
    }

    private static SchemaError? GetSchemaError(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var tableExists = connection.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @TableName;",
            new { TableName },
            transaction);

        if (tableExists != 1)
        {
            return new($"数据库缺少必需的数据表 {TableName}。");
        }

        var columns = connection.Query<TableColumnInfo>("PRAGMA table_info(TopologyNodes);", transaction: transaction)
            .ToDictionary(static c => c.Name, StringComparer.OrdinalIgnoreCase);

        if (columns.Count != ExpectedColumns.Length)
        {
            var expectedNames = ExpectedColumns.Select(static c => c.Name).ToArray();
            var missing = string.Join(", ", expectedNames.Except(columns.Keys, columns.Comparer));
            var extra = string.Join(", ", columns.Keys.Except(expectedNames, columns.Comparer));
            return new(
                "项目数据库结构与当前版本不兼容。" +
                (missing.Length > 0 ? $"缺少必需列 {missing}。" : string.Empty) +
                (extra.Length > 0 ? $"多余列 {extra}。" : string.Empty),
                $"数据表 {TableName} 期望 {ExpectedColumns.Length} 列" +
                $"（{string.Join(", ", expectedNames)}），实际 {columns.Count} 列。");
        }

        foreach (var expected in ExpectedColumns)
        {
            if (GetColumnError(columns, expected) is { } error) return error;
        }

        var foreignKeys = connection.Query<ForeignKeyInfo>("PRAGMA foreign_key_list(TopologyNodes);", transaction: transaction).ToList();
        var hasCascadeSelfFk = foreignKeys.Any(static fk =>
            string.Equals(fk.Table, TableName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(fk.From, "ParentId", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(fk.To, "Id", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(fk.On_Delete, "CASCADE", StringComparison.OrdinalIgnoreCase));

        if (!hasCascadeSelfFk)
        {
            return new($"数据表 {TableName} 缺少指向自身的 ParentId -> Id ON DELETE CASCADE 外键约束。");
        }

        var fkViolations = connection.Query("PRAGMA foreign_key_check(TopologyNodes);", transaction: transaction).Any();
        if (fkViolations)
        {
            return new($"数据表 {TableName} 存在违反外键完整性的损坏数据。");
        }

        var indexes = connection.Query<IndexInfo>("PRAGMA index_list(TopologyNodes);", transaction: transaction)
            .ToDictionary(static idx => idx.Name, StringComparer.OrdinalIgnoreCase);

        if (!indexes.TryGetValue(SiblingNameUniqueIndex, out var siblingIndex) || siblingIndex.Unique != 1)
        {
            return new($"数据表 {TableName} 缺少同父级名称唯一索引 {SiblingNameUniqueIndex}。");
        }

        if (!indexes.TryGetValue(SingleRootUniqueIndex, out var rootIndex) || rootIndex.Unique != 1)
        {
            return new($"数据表 {TableName} 缺少单根节点唯一索引 {SingleRootUniqueIndex}。");
        }

        return null;
    }

    private static SchemaError? GetColumnError(Dictionary<string, TableColumnInfo> columns, ColumnDefinition expected)
    {
        if (!columns.TryGetValue(expected.Name, out var column))
        {
            return new($"数据表 {TableName} 缺少必需列 {expected.Name}。");
        }

        if (!string.Equals(column.Type, expected.Type, StringComparison.OrdinalIgnoreCase))
        {
            return new($"数据表 {TableName} 列 {expected.Name} 类型非法：期望 {expected.Type}，实际 {column.Type}。");
        }

        var actualNotNull = column.NotNull != 0;
        if (actualNotNull != expected.NotNull)
        {
            return new($"数据表 {TableName} 列 {expected.Name} 的 NOT NULL 约束不符合规范。");
        }

        var actualPk = column.Pk != 0;
        if (actualPk != expected.PrimaryKey)
        {
            return new($"数据表 {TableName} 列 {expected.Name} 的主键约束不符合规范。");
        }

        return null;
    }

    /// <summary>
    /// 统一以标准小写 36 位字符串（Format "D"）在 SQLite TEXT 列与 .NET Guid 之间转换。
    /// </summary>
    private sealed class SqliteGuidTypeHandler : SqlMapper.TypeHandler<Guid>
    {
        public override void SetValue(IDbDataParameter parameter, Guid value)
        {
            parameter.DbType = DbType.String;
            parameter.Value = value.ToString("D");
        }

        public override Guid Parse(object value) => value switch
        {
            Guid guid => guid,
            string text when Guid.TryParseExact(text, "D", out var parsed) => parsed,
            _ => throw new InvalidDataException($"数据库中的 UUID 字段值非法：\"{value}\"。")
        };
    }

    private sealed class TopologyNodeRow
    {
        public Guid Id { get; init; }
        public Guid? ParentId { get; init; }
        public int Type { get; init; }
        public string Name { get; init; } = string.Empty;
        public int BarcodeCount { get; init; }
    }

    private sealed class BarcodeDefaultsRow
    {
        public Guid ProjectId { get; init; }
        public int CabinetDefaultCount { get; init; }
        public int LayerDefaultCount { get; init; }
        public int SlotDefaultCount { get; init; }
        public int FixtureDefaultCount { get; init; }
        public int ProductPositionDefaultCount { get; init; }
    }

    private sealed class TableColumnInfo
    {
        public string Name { get; init; } = string.Empty;
        public string Type { get; init; } = string.Empty;
        public int NotNull { get; init; }
        public int Pk { get; init; }
    }

    private sealed class ForeignKeyInfo
    {
        public string Table { get; init; } = string.Empty;
        public string From { get; init; } = string.Empty;
        public string To { get; init; } = string.Empty;
        public string On_Delete { get; init; } = string.Empty;
    }

    private sealed class IndexInfo
    {
        public string Name { get; init; } = string.Empty;
        public int Unique { get; init; }
    }
}
