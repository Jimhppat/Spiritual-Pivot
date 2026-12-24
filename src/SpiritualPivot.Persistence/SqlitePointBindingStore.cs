using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Persistence;

/// <summary>通道与 PLC 点位的绑定持久化。</summary>
internal static class SqlitePointBindingStore
{
    private const string TableName = "ChannelPoints";

    // 外键防止旧版程序删除通道或点位后留下绑定。
    private const string CreateSql = """
        CREATE TABLE IF NOT EXISTS ChannelPoints (
            DeviceId TEXT NOT NULL,
            Area TEXT NOT NULL,
            Number INTEGER NOT NULL,
            ChannelId TEXT NOT NULL,
            Position INTEGER NOT NULL UNIQUE CHECK(Position >= 0),
            OnStart TEXT NOT NULL,
            OnStop TEXT NOT NULL,
            PRIMARY KEY(DeviceId, Area, Number),
            CHECK(length(OnStart) + length(OnStop) > 0),
            FOREIGN KEY(DeviceId, Area, Number) REFERENCES ConnectionPoints(DeviceId, Area, Number) DEFERRABLE INITIALLY DEFERRED,
            FOREIGN KEY(ChannelId) REFERENCES ChannelTwins(Id) DEFERRABLE INITIALLY DEFERRED
        ) STRICT;
        """;

    public static IReadOnlyList<PointBinding> Load(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!SqliteDatabase.TableExists(connection, transaction, TableName)) return [];
        try
        {
            var rows = connection.Query<BindingRecord>(
                "SELECT ChannelId, DeviceId, Area, Number, OnStart, OnStop FROM ChannelPoints ORDER BY Position;",
                transaction: transaction);
            return Array.AsReadOnly(rows.Select(row => new PointBinding(
                row.ChannelId, row.DeviceId, row.Area, row.Number, row.OnStart, row.OnStop)).ToArray());
        }
        catch (Exception ex) when (ex is DataException or SqliteException { SqliteErrorCode: 1 })
        {
            throw new InvalidDataException($"项目的点位绑定无效：{ex.Message}", ex);
        }
    }

    public static void Replace(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<PointBinding> bindings)
    {
        connection.Execute(CreateSql, transaction: transaction);
        connection.Execute("DELETE FROM ChannelPoints;", transaction: transaction);
        connection.Execute("""
            INSERT INTO ChannelPoints (DeviceId, Area, Number, ChannelId, Position, OnStart, OnStop)
            VALUES (@DeviceId, @Area, @Number, @ChannelId, @Position, @OnStart, @OnStop);
            """, bindings.Select((binding, position) => new
        {
            binding.DeviceId, binding.Area, binding.Number, binding.ChannelId, Position = position, binding.OnStart, binding.OnStop
        }), transaction);
    }

    private sealed class BindingRecord
    {
        public Guid ChannelId { get; init; }
        public Guid DeviceId { get; init; }
        public string Area { get; init; } = string.Empty;
        public int Number { get; init; }
        public string OnStart { get; init; } = string.Empty;
        public string OnStop { get; init; } = string.Empty;
    }
}
