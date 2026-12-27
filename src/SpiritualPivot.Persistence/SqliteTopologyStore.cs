using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>拓扑节点、层级开关与条码默认值存储。</summary>
internal static class SqliteTopologyStore
{
    private const int ProfileFormatVersion = 1;
    private const string ProfileTableName = "ProjectTopology";
    private const string SettingsTableName = "ProjectSettings";

    internal sealed record TopologyData(List<TopologyNode> Nodes, TopologyProfile Profile);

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
        CREATE INDEX IX_TopologyNodes_ParentId ON TopologyNodes (ParentId);
        CREATE UNIQUE INDEX UX_TopologyNodes_ParentId_Name ON TopologyNodes (ParentId, Name) WHERE ParentId IS NOT NULL;
        CREATE UNIQUE INDEX UX_TopologyNodes_SingleRoot ON TopologyNodes (Type) WHERE ParentId IS NULL;
        """;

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

    private const string InsertNodeSql = """
        INSERT INTO TopologyNodes (Id, ParentId, Type, Name, BarcodeCount)
        VALUES (@Id, @ParentId, @Type, @Name, @BarcodeCount);
        """;

    public static void InitializeDatabase(
        SqliteConnection connection,
        SqliteTransaction transaction,
        TopologyTree tree,
        BarcodeDefaultProfile? barcodeDefaults = null)
    {
        connection.Execute(CreateSchemaSql, transaction: transaction);
        connection.Execute(CreateSettingsSchemaSql, transaction: transaction);
        SqliteGroupChannelStore.CreateGroupTables(connection, transaction);

        InsertTreeBreadthFirst(connection, transaction, tree);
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

    public static BarcodeDefaultProfile LoadBarcodeDefaults(
        SqliteConnection connection, SqliteTransaction? transaction, Guid projectId)
    {
        if (!SqliteDatabase.TableExists(connection, transaction, SettingsTableName))
            return BarcodeDefaultProfile.Empty;

        try
        {
            var row = connection.QuerySingleOrDefault<BarcodeDefaultsRow>(
                """
                SELECT ProjectId, CabinetDefaultCount, LayerDefaultCount, SlotDefaultCount,
                       FixtureDefaultCount, ProductPositionDefaultCount
                FROM ProjectSettings WHERE ProjectId = @ProjectId;
                """, new { ProjectId = projectId }, transaction);
            if (row is null) return BarcodeDefaultProfile.Empty;

            var profile = new BarcodeDefaultProfile(
                row.CabinetDefaultCount, row.LayerDefaultCount, row.SlotDefaultCount,
                row.FixtureDefaultCount, row.ProductPositionDefaultCount);
            profile.Validate();
            return profile;
        }
        catch (Exception ex) when (ex is ArgumentException or DataException or SqliteException { SqliteErrorCode: 1 })
        {
            throw new InvalidDataException("项目默认条码数量配置非法。", ex);
        }
    }

    public static void UpsertBarcodeDefaults(
        SqliteConnection connection, SqliteTransaction transaction, Guid projectId, BarcodeDefaultProfile defaults)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        defaults.Validate();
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
                CabinetDefaultCount = defaults.CabinetCount,
                LayerDefaultCount = defaults.LayerCount,
                SlotDefaultCount = defaults.SlotCount,
                FixtureDefaultCount = defaults.FixtureCount,
                ProductPositionDefaultCount = defaults.ProductPositionCount
            }, transaction);
    }

    public static void InsertNode(SqliteConnection connection, SqliteTransaction transaction, TopologyNode node) =>
        connection.Execute(InsertNodeSql,
            new { node.Id, node.ParentId, Type = (int)node.Type, node.Name, node.BarcodeCount }, transaction);

    public static void UpdateNodeName(
        SqliteConnection connection, SqliteTransaction transaction, Guid nodeId, string normalizedName)
    {
        var affected = connection.Execute(
            "UPDATE TopologyNodes SET Name = @Name WHERE Id = @Id;",
            new { Id = nodeId, Name = normalizedName }, transaction);
        if (affected != 1)
            throw new InvalidOperationException($"更新节点名称失败，数据库中未找到目标节点：{nodeId:D}。");
    }

    public static void DeleteNode(SqliteConnection connection, SqliteTransaction transaction, Guid nodeId)
    {
        var affected = connection.Execute("DELETE FROM TopologyNodes WHERE Id = @Id;", new { Id = nodeId }, transaction);
        if (affected != 1)
            throw new InvalidOperationException($"删除节点失败，数据库中未找到目标节点：{nodeId:D}。");
    }

    public static void ReplaceAllNodes(SqliteConnection connection, SqliteTransaction transaction, TopologyTree tree)
    {
        connection.Execute("DELETE FROM TopologyNodes;", transaction: transaction);
        InsertTreeBreadthFirst(connection, transaction, tree);
    }

    public static TopologyData? TryLoadNodes(string databaseFilePath, out SchemaError? error)
    {
        try
        {
            using var connection = SqliteDatabase.OpenConnection(databaseFilePath, SqliteOpenMode.ReadOnly);
            return TryLoadNodes(connection, transaction: null, databaseFilePath, out error);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteDatabase.CorruptErrorCode or SqliteDatabase.NotADatabaseErrorCode)
        {
            throw new InvalidDataException($"项目数据库文件损坏或不是有效的 SQLite 数据库：{databaseFilePath}。", ex);
        }
    }

    public static TopologyData LoadNodes(SqliteConnection connection, SqliteTransaction? transaction, string databaseFilePath) =>
        TryLoadNodes(connection, transaction, databaseFilePath, out var error) ?? throw error!.ToException();

    private static TopologyData? TryLoadNodes(
        SqliteConnection connection, SqliteTransaction? transaction, string databaseFilePath, out SchemaError? error)
    {
        try
        {
            error = SqliteSchemaValidator.GetSchemaError(connection, transaction);
            if (error is not null) return null;

            var rows = connection.Query<TopologyNodeRow>(
                "SELECT Id, ParentId, Type, Name, BarcodeCount FROM TopologyNodes;", transaction: transaction);
            var nodes = rows.Select(ParseNodeRow).ToList();
            return new TopologyData(nodes, LoadProfile(connection, transaction, nodes));
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteDatabase.CorruptErrorCode or SqliteDatabase.NotADatabaseErrorCode)
        {
            throw new InvalidDataException($"项目数据库文件损坏或不是有效的 SQLite 数据库：{databaseFilePath}。", ex);
        }
    }

    private static TopologyNode ParseNodeRow(TopologyNodeRow row)
    {
        if (string.IsNullOrWhiteSpace(row.Name) || !TopologyTree.NameComparer.Equals(row.Name, row.Name.Trim()))
            throw new InvalidDataException($"数据库中节点 {row.Id:D} 的名称为空或包含未清理空白。");

        var nodeType = (NodeType)row.Type;
        if (!Enum.IsDefined(nodeType))
            throw new InvalidDataException($"数据库中节点 {row.Id:D} 的类型值非法：{row.Type}。");

        try { return new TopologyNode(row.Id, row.Name, nodeType, row.ParentId, row.BarcodeCount); }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException($"数据库中节点 {row.Id:D} 的记录违反节点模型或 UUID v7 约束。", ex);
        }
    }

    private static TopologyProfile LoadProfile(
        SqliteConnection connection, SqliteTransaction? transaction, IReadOnlyList<TopologyNode> nodes)
    {
        var version = connection.ExecuteScalar<long>("PRAGMA user_version;", transaction: transaction);
        var hasProfile = SqliteDatabase.TableExists(connection, transaction, ProfileTableName);
        if (version == 0 && !hasProfile) return TopologyProfile.Full;
        if (version != ProfileFormatVersion)
            throw new InvalidDataException($"项目拓扑格式版本 {version} 不受支持或与配置表不一致。");
        if (!hasProfile) throw new InvalidDataException("项目缺少拓扑配置表 ProjectTopology。");

        try
        {
            using var reader = connection.ExecuteReader(
                "SELECT ProjectId, EnableLayer, EnableSlot, EnableFixture FROM ProjectTopology;", transaction: transaction);
            if (!reader.Read()) throw new InvalidDataException("项目缺少拓扑配置记录。");
            if (reader[0] is not string id || !Guid.TryParseExact(id, "D", out var projectId) ||
                !nodes.Any(n => n.Type == NodeType.Project && n.Id == projectId))
                throw new InvalidDataException("拓扑配置与项目根节点不匹配。");

            var profile = new TopologyProfile(ReadSwitch(reader, 1), ReadSwitch(reader, 2), ReadSwitch(reader, 3));
            if (reader.Read()) throw new InvalidDataException("项目存在多条拓扑配置记录。");
            return profile;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
        {
            throw new InvalidDataException("项目拓扑配置表结构不兼容。", ex);
        }
    }

    private static bool ReadSwitch(System.Data.IDataReader reader, int column) => reader[column] switch
    {
        0L => false,
        1L => true,
        _ => throw new InvalidDataException($"拓扑配置 {reader.GetName(column)} 必须为 0 或 1。")
    };

    private static void InsertTreeBreadthFirst(SqliteConnection connection, SqliteTransaction transaction, TopologyTree tree)
    {
        var queue = new Queue<TopologyNode>();
        queue.Enqueue(tree.Root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            InsertNode(connection, transaction, current);
            foreach (var child in tree.GetChildren(current.Id)) queue.Enqueue(child);
        }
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
}
