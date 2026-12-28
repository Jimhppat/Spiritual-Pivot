using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>项目层级开关与拓扑格式版本存储。</summary>
internal static class SqliteProfileStore
{
    private const int SingleFixtureVersion = 1;
    private const int NestedFixtureVersion = 2;
    private const string TableName = "ProjectTopology";

    private const string CreateSql = """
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

    public static void Create(SqliteConnection connection, SqliteTransaction transaction, TopologyTree tree)
    {
        var profile = tree.Profile;
        connection.Execute(CreateSql, new
        {
            ProjectId = tree.Root.Id, profile.EnableLayer, profile.EnableSlot, profile.EnableFixture
        }, transaction);
        // 单层项目沿用旧版本号，旧程序仍能打开。
        var version = profile.AllowNestedFixtures ? NestedFixtureVersion : SingleFixtureVersion;
        connection.Execute($"PRAGMA user_version = {version};", transaction: transaction);
    }

    public static TopologyProfile Load(
        SqliteConnection connection, SqliteTransaction? transaction, IReadOnlyList<TopologyNode> nodes)
    {
        var version = connection.ExecuteScalar<long>("PRAGMA user_version;", transaction: transaction);
        var hasProfile = SqliteDatabase.TableExists(connection, transaction, TableName);
        if (version == 0 && !hasProfile) return TopologyProfile.Full;
        if (version is not (SingleFixtureVersion or NestedFixtureVersion))
            throw new InvalidDataException($"项目拓扑格式版本 {version} 不受支持或与配置表不一致。");
        if (!hasProfile) throw new InvalidDataException("项目缺少拓扑配置表 ProjectTopology。");

        var profile = ReadSwitches(connection, transaction, nodes);
        if (version != NestedFixtureVersion) return profile;
        if (!profile.EnableFixture) throw new InvalidDataException("拓扑配置为多层治具，但没有启用治具。");
        if (!SqliteBarcodeDefaultStore.HasNestedTable(connection, transaction))
            throw new InvalidDataException("拓扑配置缺少下级治具的条码默认值表。");
        return profile with { AllowNestedFixtures = true };
    }

    private static TopologyProfile ReadSwitches(
        SqliteConnection connection, SqliteTransaction? transaction, IReadOnlyList<TopologyNode> nodes)
    {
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

    private static bool ReadSwitch(IDataReader reader, int column) => reader[column] switch
    {
        0L => false,
        1L => true,
        _ => throw new InvalidDataException($"拓扑配置 {reader.GetName(column)} 必须为 0 或 1。")
    };
}
