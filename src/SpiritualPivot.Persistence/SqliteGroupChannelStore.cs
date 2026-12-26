using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>节点分组与逻辑通道表持久化。</summary>
internal static class SqliteGroupChannelStore
{
    private const string ChannelsTableName = "ChannelTwins";

    private const string CreateChannelSchemaSql = """
        CREATE TABLE IF NOT EXISTS ChannelTwins (
            Id TEXT NOT NULL PRIMARY KEY,
            NodeId TEXT NOT NULL,
            Name TEXT NOT NULL CHECK (length(trim(Name)) > 0),
            Position INTEGER NOT NULL UNIQUE CHECK (Position >= 0),
            Function TEXT NOT NULL DEFAULT 'None',
            UNIQUE (NodeId, Name),
            FOREIGN KEY (NodeId) REFERENCES TopologyNodes(Id) DEFERRABLE INITIALLY DEFERRED
        );
        """;

    public static void CreateGroupTables(SqliteConnection connection, SqliteTransaction transaction)
    {
        foreach (var kind in Enum.GetValues<NodeGroupKind>())
            connection.Execute(CreateGroupSchemaSql(kind), transaction: transaction);
    }

    public static IReadOnlyList<NodeGroup> LoadGroups(
        SqliteConnection connection, SqliteTransaction? transaction, NodeGroupKind kind)
    {
        var (groupTable, memberTable) = TablesOf(kind);
        if (!SqliteDatabase.TableExists(connection, transaction, groupTable)) return [];

        var parentColumn = HasParent(connection, transaction, groupTable) ? "ParentId" : "NULL AS ParentId";
        var rows = connection.Query<GroupRow>(
            $"SELECT Id, Name, {parentColumn} FROM {groupTable} ORDER BY Position;", transaction: transaction).ToList();
        var members = SqliteDatabase.TableExists(connection, transaction, memberTable)
            ? connection.Query<GroupMemberRow>(
                $"SELECT NodeId, GroupId FROM {memberTable};", transaction: transaction).ToList()
            : [];

        var label = NodeGroup.LabelOf(kind);
        var groupIds = rows.Select(static row => row.Id).ToHashSet();
        if (members.Any(member => !groupIds.Contains(member.GroupId)))
            throw new InvalidDataException($"项目{label}成员指向不存在的{label}。");

        var membersByGroup = members.ToLookup(static member => member.GroupId, static member => member.NodeId);
        try
        {
            return Array.AsReadOnly(rows.Select(row => new NodeGroup(kind, row.Id, row.Name, membersByGroup[row.Id], row.ParentId)).ToArray());
        }
        catch (ArgumentException ex) { throw new InvalidDataException($"项目{label}数据非法。", ex); }
    }

    /// <summary>磁盘内容不同才重写，含级联删掉的成员。</summary>
    public static void SyncGroups(
        SqliteConnection connection, SqliteTransaction transaction, NodeGroupKind kind, IReadOnlyList<NodeGroup> groups)
    {
        if (LoadGroups(connection, transaction, kind).SequenceEqual(groups)) return;

        var (groupTable, memberTable) = TablesOf(kind);
        connection.Execute(CreateGroupSchemaSql(kind), transaction: transaction);
        if (!HasParent(connection, transaction, groupTable))
            connection.Execute($"ALTER TABLE {groupTable} ADD COLUMN ParentId TEXT NULL REFERENCES {groupTable}(Id) DEFERRABLE INITIALLY DEFERRED;",
                transaction: transaction);
        connection.Execute($"DELETE FROM {memberTable}; DELETE FROM {groupTable};", transaction: transaction);

        for (var position = 0; position < groups.Count; position++)
        {
            var group = groups[position];
            connection.Execute(
                $"INSERT INTO {groupTable} (Id, Name, Position, ParentId) VALUES (@Id, @Name, @Position, @ParentId);",
                new { group.Id, group.Name, Position = position, group.ParentId }, transaction);
            connection.Execute(
                $"INSERT INTO {memberTable} (NodeId, GroupId) VALUES (@NodeId, @GroupId);",
                group.MemberIds.Select(nodeId => new { NodeId = nodeId, GroupId = group.Id }), transaction);
        }
    }

    private static bool HasParent(SqliteConnection connection, SqliteTransaction? transaction, string table) =>
        HasColumn(connection, transaction, table, "ParentId");

    private static bool HasColumn(SqliteConnection connection, SqliteTransaction? transaction, string table, string column) =>
        connection.ExecuteScalar<long>("SELECT COUNT(*) FROM pragma_table_info(@table) WHERE name = @column;",
            new { table, column }, transaction) == 1;

    private static (string Groups, string Members) TablesOf(NodeGroupKind kind) => kind switch
    {
        NodeGroupKind.Control => ("ControlGroups", "ControlGroupMembers"),
        NodeGroupKind.TemperatureZone => ("TemperatureZones", "TemperatureZoneMembers"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知的分组用途。")
    };

    private static string CreateGroupSchemaSql(NodeGroupKind kind)
    {
        var (groupTable, memberTable) = TablesOf(kind);
        return $"""
            CREATE TABLE IF NOT EXISTS {groupTable} (
                Id TEXT NOT NULL PRIMARY KEY,
                ParentId TEXT NULL REFERENCES {groupTable}(Id) DEFERRABLE INITIALLY DEFERRED,
                Name TEXT NOT NULL UNIQUE,
                Position INTEGER NOT NULL UNIQUE,
                CHECK (length(trim(Id)) > 0),
                CHECK (length(trim(Name)) > 0),
                CHECK (Position >= 0)
            );
            CREATE TABLE IF NOT EXISTS {memberTable} (
                NodeId TEXT NOT NULL PRIMARY KEY,
                GroupId TEXT NOT NULL,
                FOREIGN KEY (NodeId) REFERENCES TopologyNodes(Id) ON DELETE CASCADE,
                FOREIGN KEY (GroupId) REFERENCES {groupTable}(Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_{memberTable}_GroupId ON {memberTable} (GroupId);
            """;
    }

    public static IReadOnlyList<ChannelTwin> LoadChannels(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!SqliteDatabase.TableExists(connection, transaction, ChannelsTableName)) return [];
        try
        {
            // 早期的通道没有功能，再次保存时补上这一列。
            var function = HasColumn(connection, transaction, ChannelsTableName, "Function") ? "Function" : "'None' AS Function";
            var rows = connection.Query<ChannelRow>(
                $"SELECT Id, NodeId, Name, {function} FROM ChannelTwins ORDER BY Position;", transaction: transaction);
            return Array.AsReadOnly(rows.Select(row => new ChannelTwin(row.Id, row.NodeId, row.Name, ParseFunction(row))).ToArray());
        }
        catch (Exception ex) when (ex is ArgumentException or DataException)
        {
            throw new InvalidDataException("项目通道标识或名称非法。", ex);
        }
    }

    public static void ReplaceChannels(
        SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<ChannelTwin> channels)
    {
        connection.Execute(CreateChannelSchemaSql, transaction: transaction);
        if (!HasColumn(connection, transaction, ChannelsTableName, "Function"))
            connection.Execute("ALTER TABLE ChannelTwins ADD COLUMN Function TEXT NOT NULL DEFAULT 'None';", transaction: transaction);
        connection.Execute("DELETE FROM ChannelTwins;", transaction: transaction);
        connection.Execute(
            "INSERT INTO ChannelTwins (Id, NodeId, Name, Position, Function) VALUES (@Id, @NodeId, @Name, @Position, @Function);",
            channels.Select((channel, position) => new
            {
                channel.Id, channel.NodeId, channel.Name, Position = position, Function = channel.Function.ToString()
            }), transaction);
    }

    // 只认名称，数字写法不算。
    private static ChannelFunction ParseFunction(ChannelRow row) =>
        Enum.GetValues<ChannelFunction>().Where(value => value.ToString() == row.Function).Cast<ChannelFunction?>().FirstOrDefault()
        ?? throw new InvalidDataException($"项目的通道“{row.Name}”功能“{row.Function}”无法识别，可能由更新的版本保存。");

    private sealed class ChannelRow
    {
        public Guid Id { get; init; }
        public Guid NodeId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Function { get; init; } = string.Empty;
    }

    private sealed class GroupRow
    {
        public Guid Id { get; init; }
        public Guid? ParentId { get; init; }
        public string Name { get; init; } = string.Empty;
    }

    private sealed class GroupMemberRow
    {
        public Guid NodeId { get; init; }
        public Guid GroupId { get; init; }
    }
}
