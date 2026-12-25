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
            Presets TEXT NOT NULL DEFAULT '',
            Step INTEGER NOT NULL DEFAULT 1,
            Function TEXT NOT NULL DEFAULT 'None',
            ZoneId TEXT NULL REFERENCES TemperatureZones(Id) DEFERRABLE INITIALLY DEFERRED,
            PointId TEXT NULL,
            NodeId TEXT NULL REFERENCES TopologyNodes(Id) DEFERRABLE INITIALLY DEFERRED,
            ControlGroupId TEXT NULL REFERENCES ControlGroups(Id) DEFERRABLE INITIALLY DEFERRED,
            Role TEXT NOT NULL DEFAULT 'None',
            PRIMARY KEY(DeviceId, Area, Number),
            UNIQUE(DeviceId, Name),
            FOREIGN KEY(DeviceId) REFERENCES ConnectionDevices(Id) DEFERRABLE INITIALLY DEFERRED
        ) STRICT;
        """;

    // 早期的点表没有这些列，按默认值读取，再次保存时补上。
    private static readonly (string Name, string Definition, string Default)[] AddedColumns =
    [
        ("Scale", "TEXT NOT NULL DEFAULT '1'", "'1'"), ("Presets", "TEXT NOT NULL DEFAULT ''", "''"),
        ("Step", "INTEGER NOT NULL DEFAULT 1", "1"), ("Function", "TEXT NOT NULL DEFAULT 'None'", "'None'"),
        ("ZoneId", "TEXT NULL REFERENCES TemperatureZones(Id) DEFERRABLE INITIALLY DEFERRED", "NULL"),
        ("PointId", "TEXT NULL", "NULL"),
        ("NodeId", "TEXT NULL REFERENCES TopologyNodes(Id) DEFERRABLE INITIALLY DEFERRED", "NULL"),
        ("ControlGroupId", "TEXT NULL REFERENCES ControlGroups(Id) DEFERRABLE INITIALLY DEFERRED", "NULL"),
        ("Role", "TEXT NOT NULL DEFAULT 'None'", "'None'")
    ];

    public static IReadOnlyList<PlcPoint> Load(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!SqliteDatabase.TableExists(connection, transaction, TableName)) return [];
        try
        {
            var added = string.Join(", ", AddedColumns.Select(column =>
                HasColumn(connection, transaction, column.Name) ? column.Name : $"{column.Default} AS {column.Name}"));
            var rows = connection.Query<PointRecord>(
                $"SELECT DeviceId, Area, Number, Name, Type, CanWrite, Note, {added} FROM ConnectionPoints ORDER BY Position;",
                transaction: transaction);
            return LegacyPointBindings.Apply(connection, transaction, Array.AsReadOnly(rows.Select(row => new PlcPoint(
                row.DeviceId, row.Area, row.Number, row.Name, Parse<PointType>(row, "数据类型", row.Type), row.CanWrite, row.Note,
                ParseScale(row), row.Presets, row.Step, ParseFunction(row), row.ZoneId)
            {
                PointId = row.PointId, NodeId = row.NodeId, ControlGroupId = row.ControlGroupId,
                Role = Parse<PointRole>(row, "信号", row.Role)
            }).ToArray()));
        }
        catch (Exception ex) when (ex is DataException or SqliteException { SqliteErrorCode: 1 })
        {
            throw new InvalidDataException($"项目的点位表无效：{ex.Message}", ex);
        }
    }

    /// <summary>旧表首次提交时补齐标识，读库不写入。</summary>
    public static IReadOnlyList<PlcPoint> UpgradeIdentities(SqliteConnection connection, SqliteTransaction transaction,
        IReadOnlyList<PlcPoint> points)
    {
        if (points.All(point => point.PointId.HasValue)) return points;
        if (!points.Any(point => point.PointId.HasValue) &&
            (!SqliteDatabase.TableExists(connection, transaction, TableName) || HasColumn(connection, transaction, "PointId")))
            return points;
        return Array.AsReadOnly(points.Select(point => point.PointId.HasValue
            ? point : point with { PointId = Guid.CreateVersion7() }).ToArray());
    }

    public static void Replace(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<PlcPoint> points)
    {
        LegacyPointBindings.Drop(connection, transaction);
        // 点位引用温区，温区表要先存在。
        SqliteGroupChannelStore.CreateGroupTables(connection, transaction);
        connection.Execute(CreateSql, transaction: transaction);
        foreach (var (name, definition, _) in AddedColumns.Where(column => !HasColumn(connection, transaction, column.Name)))
            connection.Execute($"ALTER TABLE ConnectionPoints ADD COLUMN {name} {definition};", transaction: transaction);
        connection.Execute("DELETE FROM ConnectionPoints;", transaction: transaction);
        connection.Execute("""
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ConnectionPoints_PointId ON ConnectionPoints(PointId);
            """, transaction: transaction);
        connection.Execute("""
            INSERT INTO ConnectionPoints (DeviceId, Area, Number, Name, Position, Type, CanWrite, Note, Scale, Presets, Step, Function,
                ZoneId, PointId, NodeId, ControlGroupId, Role)
            VALUES (@DeviceId, @Area, @Number, @Name, @Position, @Type, @CanWrite, @Note, @Scale, @Presets, @Step, @Function,
                @ZoneId, @PointId, @NodeId, @ControlGroupId, @Role);
            """, points.Select((point, position) => new
        {
            point.DeviceId, point.Area, point.Number, point.Name, Position = position,
            Type = point.Type.ToString(), point.CanWrite, point.Note,
            Scale = point.Scale.ToString(CultureInfo.InvariantCulture), point.Presets, point.Step,
            Function = point.Function.ToString(), point.ZoneId, point.PointId, point.NodeId, point.ControlGroupId,
            Role = point.Role.ToString()
        }), transaction);
    }

    private static bool HasColumn(SqliteConnection connection, SqliteTransaction? transaction, string name) => connection.ExecuteScalar<long>(
        "SELECT COUNT(*) FROM pragma_table_info('ConnectionPoints') WHERE name = @name;", new { name }, transaction) == 1;

    private static decimal ParseScale(PointRecord row) =>
        decimal.TryParse(row.Scale, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) ? scale
            : throw new InvalidDataException($"项目的点位表无效：点位 {row.Area}{row.Number} 的倍数“{row.Scale}”无法识别。");

    // 早期的“温区设定”并入温度参数。
    private static PointFunction ParseFunction(PointRecord row) => row.Function == "ZoneTemperature"
        ? PointFunction.TemperatureParameter : Parse<PointFunction>(row, "功能", row.Function);

    // 只认名称，数字写法不算。
    private static T Parse<T>(PointRecord row, string column, string text) where T : struct, Enum =>
        Enum.GetValues<T>().Where(value => value.ToString() == text).Cast<T?>().FirstOrDefault()
        ?? throw new InvalidDataException($"项目的点位表无效：点位 {row.Area}{row.Number} 的{column}“{text}”无法识别。");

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
        public string Presets { get; init; } = string.Empty;
        public int Step { get; init; }
        public string Function { get; init; } = string.Empty;
        public Guid? ZoneId { get; init; }
        public Guid? PointId { get; init; }
        public Guid? NodeId { get; init; }
        public Guid? ControlGroupId { get; init; }
        public string Role { get; init; } = string.Empty;
    }
}
