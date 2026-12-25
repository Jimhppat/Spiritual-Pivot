using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Persistence;

/// <summary>通道映射表持久化。</summary>
internal static class SqliteChannelBindingStore
{
    private const string TableName = "ChannelBindings";

    // 外键防止旧版程序删除通道或模块后留下映射。
    private const string CreateSql = """
        CREATE TABLE IF NOT EXISTS ChannelBindings (
            ChannelId TEXT NOT NULL PRIMARY KEY,
            DeviceId TEXT NOT NULL,
            Line INTEGER NOT NULL CHECK(Line >= 1),
            UNIQUE(DeviceId, Line),
            FOREIGN KEY(ChannelId) REFERENCES ChannelTwins(Id) DEFERRABLE INITIALLY DEFERRED,
            FOREIGN KEY(DeviceId) REFERENCES ConnectionDevices(Id) DEFERRABLE INITIALLY DEFERRED
        ) STRICT;
        """;

    public static IReadOnlyList<ChannelBinding> Load(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!SqliteDatabase.TableExists(connection, transaction, TableName)) return [];
        try
        {
            var rows = connection.Query<BindingRow>("SELECT ChannelId, DeviceId, Line FROM ChannelBindings;", transaction: transaction);
            return ChannelBinding.Sort(rows.Select(row => new ChannelBinding(row.ChannelId, row.DeviceId, row.Line)));
        }
        catch (Exception ex) when (ex is DataException or SqliteException { SqliteErrorCode: 1 })
        {
            throw new InvalidDataException($"项目的通道映射无效：{ex.Message}", ex);
        }
    }

    public static void Replace(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<ChannelBinding> bindings)
    {
        connection.Execute(CreateSql, transaction: transaction);
        connection.Execute("DELETE FROM ChannelBindings;", transaction: transaction);
        connection.Execute("INSERT INTO ChannelBindings (ChannelId, DeviceId, Line) VALUES (@ChannelId, @DeviceId, @Line);",
            bindings, transaction);
    }

    private sealed class BindingRow
    {
        public Guid ChannelId { get; init; }
        public Guid DeviceId { get; init; }
        public int Line { get; init; }
    }
}
