using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>新增节点默认条码数量存储。</summary>
internal static class SqliteBarcodeDefaultStore
{
    private const string TableName = "ProjectSettings";
    private const string NestedTableName = "NestedFixtureDefaults";

    private const string CreateSql = """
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

    // 只有允许多层治具的项目才有这张表。
    private const string CreateNestedSql = """
        CREATE TABLE NestedFixtureDefaults (
            FixtureLevel INTEGER NOT NULL PRIMARY KEY CHECK (FixtureLevel BETWEEN 2 AND 5),
            BarcodeCount INTEGER NOT NULL CHECK (BarcodeCount BETWEEN 0 AND 64)
        ) STRICT;
        """;

    public static bool HasNestedTable(SqliteConnection connection, SqliteTransaction? transaction) =>
        SqliteDatabase.TableExists(connection, transaction, NestedTableName);

    public static void Create(SqliteConnection connection, SqliteTransaction transaction, bool nestedFixtures)
    {
        connection.Execute(CreateSql, transaction: transaction);
        if (nestedFixtures) connection.Execute(CreateNestedSql, transaction: transaction);
    }

    public static BarcodeDefaultProfile Load(SqliteConnection connection, SqliteTransaction? transaction, Guid projectId)
    {
        if (!SqliteDatabase.TableExists(connection, transaction, TableName)) return BarcodeDefaultProfile.Empty;

        try
        {
            var row = connection.QuerySingleOrDefault<BarcodeDefaultsRow>(
                """
                SELECT CabinetDefaultCount, LayerDefaultCount, SlotDefaultCount,
                       FixtureDefaultCount, ProductPositionDefaultCount
                FROM ProjectSettings WHERE ProjectId = @ProjectId;
                """, new { ProjectId = projectId }, transaction);
            var profile = row is null ? BarcodeDefaultProfile.Empty : new BarcodeDefaultProfile(
                row.CabinetDefaultCount, row.LayerDefaultCount, row.SlotDefaultCount,
                row.FixtureDefaultCount, row.ProductPositionDefaultCount);
            if (HasNestedTable(connection, transaction)) profile = LoadNested(connection, transaction, profile);
            profile.Validate();
            return profile;
        }
        catch (Exception ex) when (ex is ArgumentException or DataException or SqliteException { SqliteErrorCode: 1 })
        {
            throw new InvalidDataException("项目默认条码数量配置非法。", ex);
        }
    }

    public static void Save(
        SqliteConnection connection, SqliteTransaction transaction, Guid projectId, BarcodeDefaultProfile defaults)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        defaults.Validate();
        connection.Execute(CreateSql, transaction: transaction);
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
        SaveNested(connection, transaction, defaults);
    }

    private static BarcodeDefaultProfile LoadNested(
        SqliteConnection connection, SqliteTransaction? transaction, BarcodeDefaultProfile profile)
    {
        var counts = connection.Query<(int Level, int Count)>(
                "SELECT FixtureLevel, BarcodeCount FROM NestedFixtureDefaults;", transaction: transaction)
            .ToDictionary(static row => row.Level, static row => row.Count);
        return profile with
        {
            Fixture2Count = counts.GetValueOrDefault(2),
            Fixture3Count = counts.GetValueOrDefault(3),
            Fixture4Count = counts.GetValueOrDefault(4),
            Fixture5Count = counts.GetValueOrDefault(5)
        };
    }

    private static void SaveNested(SqliteConnection connection, SqliteTransaction transaction, BarcodeDefaultProfile defaults)
    {
        (int Level, int Count)[] rows =
            [(2, defaults.Fixture2Count), (3, defaults.Fixture3Count), (4, defaults.Fixture4Count), (5, defaults.Fixture5Count)];
        if (!HasNestedTable(connection, transaction))
        {
            if (rows.Any(static row => row.Count != 0))
                throw new InvalidOperationException("项目只支持单层治具，不能保存下级治具的默认条码数量。");
            return;
        }

        connection.Execute("DELETE FROM NestedFixtureDefaults;", transaction: transaction);
        connection.Execute("INSERT INTO NestedFixtureDefaults (FixtureLevel, BarcodeCount) VALUES (@Level, @Count);",
            rows.Select(static row => new { row.Level, row.Count }), transaction);
    }

    private sealed class BarcodeDefaultsRow
    {
        public int CabinetDefaultCount { get; init; }
        public int LayerDefaultCount { get; init; }
        public int SlotDefaultCount { get; init; }
        public int FixtureDefaultCount { get; init; }
        public int ProductPositionDefaultCount { get; init; }
    }
}
