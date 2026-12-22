using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>
/// 负责 SQLite 项目结构初始化、表结构与约束校验及基于 Dapper 的参数化数据访问。
/// </summary>
internal static partial class SqliteTopologyStore
{
    private const int SqliteCorruptErrorCode = 11;
    private const int SqliteNotADatabaseErrorCode = 26;

    private const string TableName = "TopologyNodes";
    private const int ProfileFormatVersion = 1;
    private const string ProfileTableName = "ProjectTopology";
    private const string SettingsTableName = "ProjectSettings";
    private const string ControlGroupsTableName = "ControlGroups";
    private const string ControlGroupMembersTableName = "ControlGroupMembers";
    private const string ChannelsTableName = "ChannelTwins";
    private const string SiblingNameUniqueIndex = "UX_TopologyNodes_ParentId_Name";
    private const string SingleRootUniqueIndex = "UX_TopologyNodes_SingleRoot";

    private sealed record ColumnDefinition(string Name, string Type, bool NotNull = true, bool PrimaryKey = false);

    internal sealed record TopologyData(List<TopologyNode> Nodes, TopologyProfile Profile);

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

    // 整树保存会在同一事务内删除再插入原根节点。延迟检查外键，避免级联删除不可变的项目配置。
    private const string CreateProfileSql = """
        CREATE TABLE ProjectTopology (
            ProjectId TEXT NOT NULL PRIMARY KEY,
            EnableLayer INTEGER NOT NULL CHECK (EnableLayer IN (0, 1)),
            EnableSlot INTEGER NOT NULL CHECK (EnableSlot IN (0, 1)),
            EnableFixture INTEGER NOT NULL CHECK (EnableFixture IN (0, 1)),
            FOREIGN KEY (ProjectId) REFERENCES TopologyNodes(Id) DEFERRABLE INITIALLY DEFERRED
        ) STRICT;
        INSERT INTO ProjectTopology (ProjectId, EnableLayer, EnableSlot, EnableFixture)
        VALUES (@ProjectId, @EnableLayer, @EnableSlot, @EnableFixture);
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

    // 成员表以 NodeId 为主键，保证一个节点至多直接属于一个控制组；成员子树互不重叠由 ControlGroup.Validate 保证。
    // 节点被删除时成员记录随之级联删除。
    private const string CreateControlGroupSchemaSql = """
        CREATE TABLE IF NOT EXISTS ControlGroups (
            Id TEXT NOT NULL PRIMARY KEY,
            Name TEXT NOT NULL UNIQUE,
            Position INTEGER NOT NULL UNIQUE,
            CHECK (length(trim(Id)) > 0),
            CHECK (length(trim(Name)) > 0),
            CHECK (Position >= 0)
        );

        CREATE TABLE IF NOT EXISTS ControlGroupMembers (
            NodeId TEXT NOT NULL PRIMARY KEY,
            GroupId TEXT NOT NULL,
            FOREIGN KEY (NodeId) REFERENCES TopologyNodes(Id) ON DELETE CASCADE,
            FOREIGN KEY (GroupId) REFERENCES ControlGroups(Id) ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS IX_ControlGroupMembers_GroupId
            ON ControlGroupMembers (GroupId);
        """;

    // 整树保存会先清空节点。延迟检查归属，避免重写拓扑时误删通道。
    private const string CreateChannelSchemaSql = """
        CREATE TABLE IF NOT EXISTS ChannelTwins (
            Id TEXT NOT NULL PRIMARY KEY,
            NodeId TEXT NOT NULL,
            Name TEXT NOT NULL CHECK (length(trim(Name)) > 0),
            Position INTEGER NOT NULL UNIQUE CHECK (Position >= 0),
            UNIQUE (NodeId, Name),
            FOREIGN KEY (NodeId) REFERENCES TopologyNodes(Id) DEFERRABLE INITIALLY DEFERRED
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
        connection.Execute(CreateControlGroupSchemaSql, transaction: transaction);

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

        connection.Execute(CreateProfileSql, new
        {
            ProjectId = tree.Root.Id,
            tree.Profile.EnableLayer,
            tree.Profile.EnableSlot,
            tree.Profile.EnableFixture
        }, transaction);
        connection.Execute($"PRAGMA user_version = {ProfileFormatVersion};", transaction: transaction);
        UpsertBarcodeDefaults(connection, transaction, tree.Root.Id, barcodeDefaults ?? BarcodeDefaultProfile.Empty);
    }

    private static TopologyProfile LoadProfile(SqliteConnection connection, SqliteTransaction? transaction,
        IReadOnlyList<TopologyNode> nodes)
    {
        var version = connection.ExecuteScalar<long>("PRAGMA user_version;", transaction: transaction);
        var hasProfile = TableExists(connection, transaction, ProfileTableName);
        if (version == 0 && !hasProfile) return TopologyProfile.Full;
        if (version != ProfileFormatVersion)
            throw new InvalidDataException($"项目拓扑格式版本 {version} 不受支持或与配置表不一致。");
        if (!hasProfile)
            throw new InvalidDataException("项目缺少拓扑配置表 ProjectTopology。");

        try
        {
            using var reader = connection.ExecuteReader(
                "SELECT ProjectId, EnableLayer, EnableSlot, EnableFixture FROM ProjectTopology;",
                transaction: transaction);
            if (!reader.Read())
                throw new InvalidDataException("项目缺少拓扑配置记录。");
            if (reader[0] is not string id ||
                !Guid.TryParseExact(id, "D", out var projectId) ||
                !nodes.Any(n => n.Type == NodeType.Project && n.Id == projectId))
                throw new InvalidDataException("拓扑配置与项目根节点不匹配。");

            var profile = new TopologyProfile(ReadSwitch(1), ReadSwitch(2), ReadSwitch(3));
            if (reader.Read()) throw new InvalidDataException("项目存在多条拓扑配置记录。");
            return profile;

            bool ReadSwitch(int column) => reader[column] switch
            {
                0L => false,
                1L => true,
                _ => throw new InvalidDataException($"拓扑配置 {reader.GetName(column)} 必须为 0 或 1。")
            };
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
        {
            throw new InvalidDataException("项目拓扑配置表结构不兼容。", ex);
        }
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

    /// <summary>
    /// 按保存顺序读取控制组。旧项目没有控制组表时视为没有分组，首次保存时补建。与拓扑树的一致性由调用方校验。
    /// </summary>
    public static IReadOnlyList<ControlGroup> LoadControlGroups(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!TableExists(connection, transaction, ControlGroupsTableName)) return [];

        var rows = connection.Query<ControlGroupRow>(
            "SELECT Id, Name FROM ControlGroups ORDER BY Position;",
            transaction: transaction).ToList();
        var members = TableExists(connection, transaction, ControlGroupMembersTableName)
            ? connection.Query<ControlGroupMemberRow>(
                "SELECT NodeId, GroupId FROM ControlGroupMembers;",
                transaction: transaction).ToList()
            : [];

        var groupIds = rows.Select(static row => row.Id).ToHashSet();
        if (members.Any(member => !groupIds.Contains(member.GroupId)))
        {
            throw new InvalidDataException("项目控制组成员指向不存在的控制组。");
        }

        var membersByGroup = members.ToLookup(static member => member.GroupId, static member => member.NodeId);
        try
        {
            return Array.AsReadOnly(rows.Select(row => new ControlGroup(row.Id, row.Name, membersByGroup[row.Id])).ToArray());
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException("项目控制组数据非法。", ex);
        }
    }

    /// <summary>
    /// 整体替换控制组。须在 <see cref="ReplaceAllNodes"/> 之后调用，成员外键指向新写入的节点。
    /// </summary>
    public static void ReplaceControlGroups(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<ControlGroup> groups)
    {
        connection.Execute(CreateControlGroupSchemaSql, transaction: transaction);
        connection.Execute("DELETE FROM ControlGroupMembers; DELETE FROM ControlGroups;", transaction: transaction);

        for (var position = 0; position < groups.Count; position++)
        {
            var group = groups[position];
            connection.Execute(
                "INSERT INTO ControlGroups (Id, Name, Position) VALUES (@Id, @Name, @Position);",
                new { group.Id, group.Name, Position = position },
                transaction);
            connection.Execute(
                "INSERT INTO ControlGroupMembers (NodeId, GroupId) VALUES (@NodeId, @GroupId);",
                group.MemberIds.Select(nodeId => new { NodeId = nodeId, GroupId = group.Id }),
                transaction);
        }
    }

    public static IReadOnlyList<ChannelTwin> LoadChannels(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!TableExists(connection, transaction, ChannelsTableName)) return [];
        try
        {
            var rows = connection.Query<ChannelRow>(
                "SELECT Id, NodeId, Name FROM ChannelTwins ORDER BY Position;", transaction: transaction);
            return Array.AsReadOnly(rows.Select(row => new ChannelTwin(row.Id, row.NodeId, row.Name)).ToArray());
        }
        catch (Exception ex) when (ex is ArgumentException or DataException)
        {
            throw new InvalidDataException("项目通道标识或名称非法。", ex);
        }
    }

    public static void ReplaceChannels(SqliteConnection connection, SqliteTransaction transaction,
        IReadOnlyList<ChannelTwin> channels)
    {
        connection.Execute(CreateChannelSchemaSql, transaction: transaction);
        connection.Execute("DELETE FROM ChannelTwins;", transaction: transaction);
        connection.Execute(
            "INSERT INTO ChannelTwins (Id, NodeId, Name, Position) VALUES (@Id, @NodeId, @Name, @Position);",
            channels.Select((channel, position) => new { channel.Id, channel.NodeId, channel.Name, Position = position }),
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
    public static TopologyData? TryLoadNodes(string databaseFilePath, out SchemaError? error)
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
    public static TopologyData LoadNodes(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string databaseFilePath) =>
        TryLoadNodes(connection, transaction, databaseFilePath, out var error) ?? throw error!.ToException();

    private static TopologyData? TryLoadNodes(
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

            return new TopologyData(nodes, LoadProfile(connection, transaction, nodes));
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

    private static bool TableExists(SqliteConnection connection, SqliteTransaction? transaction, string tableName) =>
        connection.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @TableName;",
            new { TableName = tableName },
            transaction) == 1;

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

    private sealed class ChannelRow
    {
        public Guid Id { get; init; }
        public Guid NodeId { get; init; }
        public string Name { get; init; } = string.Empty;
    }

    private sealed class ControlGroupRow
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = string.Empty;
    }

    private sealed class ControlGroupMemberRow
    {
        public Guid NodeId { get; init; }
        public Guid GroupId { get; init; }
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
