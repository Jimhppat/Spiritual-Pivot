using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>控制组与逻辑通道表持久化。</summary>
internal static class SqliteGroupChannelStore
{
    private const string ControlGroupsTableName = "ControlGroups";
    private const string ControlGroupMembersTableName = "ControlGroupMembers";
    private const string ChannelsTableName = "ChannelTwins";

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
        CREATE INDEX IF NOT EXISTS IX_ControlGroupMembers_GroupId ON ControlGroupMembers (GroupId);
        """;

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

    public static void CreateControlGroupTables(SqliteConnection connection, SqliteTransaction transaction) =>
        connection.Execute(CreateControlGroupSchemaSql, transaction: transaction);

    public static IReadOnlyList<ControlGroup> LoadControlGroups(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!SqliteDatabase.TableExists(connection, transaction, ControlGroupsTableName)) return [];

        var rows = connection.Query<ControlGroupRow>(
            "SELECT Id, Name FROM ControlGroups ORDER BY Position;", transaction: transaction).ToList();
        var members = SqliteDatabase.TableExists(connection, transaction, ControlGroupMembersTableName)
            ? connection.Query<ControlGroupMemberRow>(
                "SELECT NodeId, GroupId FROM ControlGroupMembers;", transaction: transaction).ToList()
            : [];

        var groupIds = rows.Select(static row => row.Id).ToHashSet();
        if (members.Any(member => !groupIds.Contains(member.GroupId)))
            throw new InvalidDataException("项目控制组成员指向不存在的控制组。");

        var membersByGroup = members.ToLookup(static member => member.GroupId, static member => member.NodeId);
        try
        {
            return Array.AsReadOnly(rows.Select(row => new ControlGroup(row.Id, row.Name, membersByGroup[row.Id])).ToArray());
        }
        catch (ArgumentException ex) { throw new InvalidDataException("项目控制组数据非法。", ex); }
    }

    public static void ReplaceControlGroups(
        SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<ControlGroup> groups)
    {
        connection.Execute(CreateControlGroupSchemaSql, transaction: transaction);
        connection.Execute("DELETE FROM ControlGroupMembers; DELETE FROM ControlGroups;", transaction: transaction);

        for (var position = 0; position < groups.Count; position++)
        {
            var group = groups[position];
            connection.Execute(
                "INSERT INTO ControlGroups (Id, Name, Position) VALUES (@Id, @Name, @Position);",
                new { group.Id, group.Name, Position = position }, transaction);
            connection.Execute(
                "INSERT INTO ControlGroupMembers (NodeId, GroupId) VALUES (@NodeId, @GroupId);",
                group.MemberIds.Select(nodeId => new { NodeId = nodeId, GroupId = group.Id }), transaction);
        }
    }

    public static IReadOnlyList<ChannelTwin> LoadChannels(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!SqliteDatabase.TableExists(connection, transaction, ChannelsTableName)) return [];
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

    public static void ReplaceChannels(
        SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<ChannelTwin> channels)
    {
        connection.Execute(CreateChannelSchemaSql, transaction: transaction);
        connection.Execute("DELETE FROM ChannelTwins;", transaction: transaction);
        connection.Execute(
            "INSERT INTO ChannelTwins (Id, NodeId, Name, Position) VALUES (@Id, @NodeId, @Name, @Position);",
            channels.Select((channel, position) => new { channel.Id, channel.NodeId, channel.Name, Position = position }),
            transaction);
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
}
