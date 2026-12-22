using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Persistence;

internal static partial class SqliteTopologyStore
{
    private const string DevicesTableName = "ConnectionDevices";

    // 重写总线时会先清空再插入，归属推迟到提交时检查。不认识模块的旧版程序若删掉仍挂着模块的总线，整次保存失败，不会留下无主模块。
    private const string CreateDevicesSql = """
        CREATE TABLE IF NOT EXISTS ConnectionDevices (
            Id TEXT NOT NULL PRIMARY KEY,
            BusId TEXT NOT NULL,
            Name TEXT NOT NULL CHECK(length(trim(Name)) > 0),
            Position INTEGER NOT NULL UNIQUE CHECK(Position >= 0),
            Model TEXT NOT NULL,
            Address TEXT NOT NULL,
            UNIQUE(BusId, Name),
            UNIQUE(BusId, Address),
            FOREIGN KEY(BusId) REFERENCES ConnectionBuses(Id) DEFERRABLE INITIALLY DEFERRED
        ) STRICT;
        """;

    /// <summary>按保存顺序读取总线上的模块。旧项目没有该表时视为没有模块，规则由调用方结合总线校验。</summary>
    public static IReadOnlyList<DeviceDefinition> LoadDevices(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!TableExists(connection, transaction, DevicesTableName)) return [];
        try
        {
            var rows = connection.Query<DeviceRow>(
                "SELECT Id, BusId, Name, Model, Address FROM ConnectionDevices ORDER BY Position;", transaction: transaction);
            return Array.AsReadOnly(rows.Select(row => new DeviceDefinition(row.Id, row.Name, row.BusId, row.Model, row.Address)).ToArray());
        }
        catch (Exception ex) when (ex is DataException or SqliteException { SqliteErrorCode: 1 })
        {
            throw new InvalidDataException($"项目的总线模块无效：{ex.Message}", ex);
        }
    }

    public static void ReplaceDevices(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<DeviceDefinition> devices)
    {
        connection.Execute(CreateDevicesSql, transaction: transaction);
        connection.Execute("DELETE FROM ConnectionDevices;", transaction: transaction);
        connection.Execute("""
            INSERT INTO ConnectionDevices (Id, BusId, Name, Position, Model, Address)
            VALUES (@Id, @BusId, @Name, @Position, @Model, @Address);
            """, devices.Select((device, position) =>
            new { device.Id, device.BusId, device.Name, Position = position, device.Model, device.Address }), transaction);
    }

    private sealed class DeviceRow
    {
        public Guid Id { get; init; }
        public Guid BusId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Model { get; init; } = string.Empty;
        public string Address { get; init; } = string.Empty;
    }
}
