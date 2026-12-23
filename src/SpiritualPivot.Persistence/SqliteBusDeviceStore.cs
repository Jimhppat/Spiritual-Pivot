using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Persistence;

/// <summary>项目总线与模块表持久化。</summary>
internal static class SqliteBusDeviceStore
{
    private const string BusesTableName = "ConnectionBuses";
    private const string DevicesTableName = "ConnectionDevices";

    private const string CreateBusesSql = """
        CREATE TABLE IF NOT EXISTS ConnectionBuses (
            Id TEXT NOT NULL PRIMARY KEY,
            Name TEXT NOT NULL UNIQUE CHECK(length(trim(Name)) > 0),
            Position INTEGER NOT NULL UNIQUE CHECK(Position >= 0),
            Kind TEXT NOT NULL,
            PortName TEXT UNIQUE, BaudRate INTEGER, DataBits INTEGER, Parity INTEGER, StopBits INTEGER, FlowControl INTEGER,
            Address TEXT, Port INTEGER,
            OpenMs INTEGER NOT NULL CHECK(OpenMs > 0),
            ReadMs INTEGER NOT NULL CHECK(ReadMs > 0),
            WriteMs INTEGER NOT NULL CHECK(WriteMs > 0),
            UNIQUE(Address, Port),
            CHECK ((Kind = 'Serial' AND PortName IS NOT NULL AND BaudRate IS NOT NULL AND DataBits IS NOT NULL
                AND Parity IS NOT NULL AND StopBits IS NOT NULL AND FlowControl IS NOT NULL AND Address IS NULL AND Port IS NULL)
                OR (Kind = 'TcpClient' AND Address IS NOT NULL AND Port IS NOT NULL AND PortName IS NULL AND BaudRate IS NULL
                AND DataBits IS NULL AND Parity IS NULL AND StopBits IS NULL AND FlowControl IS NULL))
        ) STRICT;
        """;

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

    public static IReadOnlyList<BusDefinition> LoadBuses(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!SqliteDatabase.TableExists(connection, transaction, BusesTableName)) return [];
        try
        {
            using var reader = connection.ExecuteReader("""
                SELECT Id, Name, Position, Kind, PortName, BaudRate, DataBits, Parity, StopBits, FlowControl,
                       Address, Port, OpenMs, ReadMs, WriteMs FROM ConnectionBuses ORDER BY Position;
                """, transaction: transaction);
            var buses = new List<BusDefinition>();
            while (reader.Read()) buses.Add(ReadBusRow(reader, buses.Count));
            BusDefinition.Validate(buses);
            return buses.AsReadOnly();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidCastException
            or OverflowException or DataException or SqliteException { SqliteErrorCode: 1 })
        {
            throw new InvalidDataException($"项目总线配置无效：{ex.Message}", ex);
        }
    }

    public static void ReplaceBuses(
        SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<BusDefinition> buses)
    {
        connection.Execute(CreateBusesSql, transaction: transaction);
        connection.Execute("DELETE FROM ConnectionBuses;", transaction: transaction);
        connection.Execute("""
            INSERT INTO ConnectionBuses (Id, Name, Position, Kind, PortName, BaudRate, DataBits, Parity, StopBits,
                FlowControl, Address, Port, OpenMs, ReadMs, WriteMs)
            VALUES (@Id, @Name, @Position, @Kind, @PortName, @BaudRate, @DataBits, @Parity, @StopBits,
                @FlowControl, @Address, @Port, @OpenMs, @ReadMs, @WriteMs);
            """, buses.Select((bus, position) =>
        {
            var serial = bus.Endpoint as SerialEndpoint;
            var tcp = bus.Endpoint as TcpClientEndpoint;
            return new
            {
                bus.Id, bus.Name, Position = position, Kind = serial is null ? "TcpClient" : "Serial",
                PortName = serial?.PortName, BaudRate = serial?.BaudRate, DataBits = serial?.DataBits,
                Parity = (int?)serial?.Parity, StopBits = serial?.StopBits, FlowControl = (int?)serial?.FlowControl,
                Address = tcp?.Address, Port = tcp?.Port, bus.Timeouts.OpenMs, bus.Timeouts.ReadMs, bus.Timeouts.WriteMs
            };
        }), transaction);
    }

    public static IReadOnlyList<DeviceDefinition> LoadDevices(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!SqliteDatabase.TableExists(connection, transaction, DevicesTableName)) return [];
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

    public static void ReplaceDevices(
        SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<DeviceDefinition> devices)
    {
        connection.Execute(CreateDevicesSql, transaction: transaction);
        connection.Execute("DELETE FROM ConnectionDevices;", transaction: transaction);
        connection.Execute("""
            INSERT INTO ConnectionDevices (Id, BusId, Name, Position, Model, Address)
            VALUES (@Id, @BusId, @Name, @Position, @Model, @Address);
            """, devices.Select((device, position) =>
            new { device.Id, device.BusId, device.Name, Position = position, device.Model, device.Address }), transaction);
    }

    private static BusDefinition ReadBusRow(IDataReader reader, int expectedPosition)
    {
        if (ReadInt(reader, 2) != expectedPosition || !Guid.TryParseExact(reader[0] as string, "D", out var id))
            throw new InvalidDataException("总线标识或排序无效。");

        BusEndpoint endpoint = reader[3] switch
        {
            "Serial" when reader.IsDBNull(10) && reader.IsDBNull(11) =>
                new SerialEndpoint(reader.GetString(4), ReadInt(reader, 5), ReadInt(reader, 6),
                    (SerialParity)ReadInt(reader, 7), ReadInt(reader, 8), (SerialFlowControl)ReadInt(reader, 9)),
            "TcpClient" when Enumerable.Range(4, 6).All(reader.IsDBNull) =>
                new TcpClientEndpoint(reader.GetString(10), ReadInt(reader, 11)),
            _ => throw new InvalidDataException("总线连接类型与参数不匹配。")
        };
        return new BusDefinition(id, reader.GetString(1), endpoint,
            new BusTimeouts(ReadInt(reader, 12), ReadInt(reader, 13), ReadInt(reader, 14)));
    }

    private static int ReadInt(IDataReader reader, int i) => reader[i] is long value
        ? checked((int)value)
        : throw new InvalidDataException($"总线字段 {reader.GetName(i)} 必须是整数。");

    private sealed class DeviceRow
    {
        public Guid Id { get; init; }
        public Guid BusId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Model { get; init; } = string.Empty;
        public string Address { get; init; } = string.Empty;
    }
}
