using System.Data;
using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Persistence;

/// <summary>PLC 点表持久化。</summary>
internal static class SqlitePointStore
{
    private const string TableName = "ConnectionPoints";

    // 外键防止旧版程序删除模块后留下点表。
    private const string CreateSql = """
        CREATE TABLE IF NOT EXISTS ConnectionPoints (
            DeviceId TEXT NOT NULL,
            Area TEXT NOT NULL CHECK(length(trim(Area)) > 0),
            Number INTEGER NOT NULL CHECK(Number >= 0),
            Name TEXT NOT NULL CHECK(length(trim(Name)) > 0),
            Position INTEGER NOT NULL UNIQUE CHECK(Position >= 0),
            Type TEXT NOT NULL,
            CanWrite INTEGER NOT NULL CHECK(CanWrite IN (0, 1)),
            Note TEXT NOT NULL,
            Scale TEXT NOT NULL DEFAULT '1',
            PRIMARY KEY(DeviceId, Area, Number),
            UNIQUE(DeviceId, Name),
            FOREIGN KEY(DeviceId) REFERENCES ConnectionDevices(Id) DEFERRABLE INITIALLY DEFERRED
        ) STRICT;
        """;

    public static IReadOnlyList<PlcPoint> Load(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!SqliteDatabase.TableExists(connection, transaction, TableName)) return [];
        try
        {
            var scale = HasScale(connection, transaction) ? "Scale" : "'1' AS Scale";
            var rows = connection.Query<PointRecord>(
                $"SELECT DeviceId, Area, Number, Name, Type, CanWrite, Note, {scale} FROM ConnectionPoints ORDER BY Position;",
                transaction: transaction);
            return Array.AsReadOnly(rows.Select(row => new PlcPoint(
                row.DeviceId, row.Area, row.Number, row.Name, ParseType(row), row.CanWrite, row.Note, ParseScale(row))).ToArray());
        }
        catch (Exception ex) when (ex is DataException or SqliteException { SqliteErrorCode: 1 })
        {
            throw new InvalidDataException($"项目的点位表无效：{ex.Message}", ex);
        }
    }

    public static void Replace(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<PlcPoint> points)
    {
        connection.Execute(CreateSql, transaction: transaction);
        if (!HasScale(connection, transaction))
            connection.Execute("ALTER TABLE ConnectionPoints ADD COLUMN Scale TEXT NOT NULL DEFAULT '1';", transaction: transaction);
        connection.Execute("DELETE FROM ConnectionPoints;", transaction: transaction);
        connection.Execute("""
            INSERT INTO ConnectionPoints (DeviceId, Area, Number, Name, Position, Type, CanWrite, Note, Scale)
            VALUES (@DeviceId, @Area, @Number, @Name, @Position, @Type, @CanWrite, @Note, @Scale);
            """, points.Select((point, position) => new
        {
            point.DeviceId, point.Area, point.Number, point.Name, Position = position,
            Type = point.Type.ToString(), point.CanWrite, point.Note,
            Scale = point.Scale.ToString(CultureInfo.InvariantCulture)
        }), transaction);
    }

    // 早期保存的点表没有倍数，按 1 读取，再次保存时补上。
    private static bool HasScale(SqliteConnection connection, SqliteTransaction? transaction) => connection.ExecuteScalar<long>(
        "SELECT COUNT(*) FROM pragma_table_info('ConnectionPoints') WHERE name = 'Scale';", transaction: transaction) == 1;

    private static decimal ParseScale(PointRecord row) =>
        decimal.TryParse(row.Scale, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) ? scale
            : throw new InvalidDataException($"项目的点位表无效：点位 {row.Area}{row.Number} 的倍数“{row.Scale}”无法识别。");

    private static PointType ParseType(PointRecord row) =>
        Enum.GetValues<PointType>().Where(type => type.ToString() == row.Type).Cast<PointType?>().FirstOrDefault()
        ?? throw new InvalidDataException($"项目的点位表无效：点位 {row.Area}{row.Number} 的数据类型“{row.Type}”无法识别。");

    private sealed class PointRecord
    {
        public Guid DeviceId { get; init; }
        public string Area { get; init; } = string.Empty;
        public int Number { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Type { get; init; } = string.Empty;
        public bool CanWrite { get; init; }
        public string Note { get; init; } = string.Empty;
        public string Scale { get; init; } = string.Empty;
    }
}
