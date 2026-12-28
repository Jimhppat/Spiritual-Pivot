using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>拓扑节点存储与新项目建表。</summary>
internal static class SqliteTopologyStore
{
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
            CHECK (Type BETWEEN 1 AND 10),
            CHECK ((Type = 1 AND ParentId IS NULL) OR (Type <> 1 AND ParentId IS NOT NULL)),
            CHECK (ParentId IS NULL OR ParentId <> Id),
            CHECK (BarcodeCount BETWEEN 0 AND 64),
            CHECK (Type <> 1 OR BarcodeCount = 0)
        );
        CREATE INDEX IX_TopologyNodes_ParentId ON TopologyNodes (ParentId);
        CREATE UNIQUE INDEX UX_TopologyNodes_ParentId_Name ON TopologyNodes (ParentId, Name) WHERE ParentId IS NOT NULL;
        CREATE UNIQUE INDEX UX_TopologyNodes_SingleRoot ON TopologyNodes (Type) WHERE ParentId IS NULL;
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
        SqliteBarcodeDefaultStore.Create(connection, transaction, tree.Profile.AllowNestedFixtures);
        SqliteGroupChannelStore.CreateGroupTables(connection, transaction);

        InsertTreeBreadthFirst(connection, transaction, tree);
        SqliteProfileStore.Create(connection, transaction, tree);
        SqliteBarcodeDefaultStore.Save(connection, transaction, tree.Root.Id, barcodeDefaults ?? BarcodeDefaultProfile.Empty);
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
            return new TopologyData(nodes, SqliteProfileStore.Load(connection, transaction, nodes));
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
}
