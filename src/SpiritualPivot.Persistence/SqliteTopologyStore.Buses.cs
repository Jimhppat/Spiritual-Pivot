using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;

namespace SpiritualPivot.Persistence;

internal static partial class SqliteTopologyStore
{
    // 总线按项目独立保存，不关联整树重写时会被删除再插入的物理节点。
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

    public static IReadOnlyList<BusDefinition> LoadBuses(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!TableExists(connection, transaction, "ConnectionBuses")) return [];
        try
        {
            using var reader = connection.ExecuteReader("""
                SELECT Id, Name, Position, Kind, PortName, BaudRate, DataBits, Parity, StopBits, FlowControl,
                       Address, Port, OpenMs, ReadMs, WriteMs FROM ConnectionBuses ORDER BY Position;
                """, transaction: transaction);
            var buses = new List<BusDefinition>();
            int Number(int i) => reader[i] is long value ? checked((int)value) :
                throw new InvalidDataException($"总线字段 {reader.GetName(i)} 必须是整数。");
            while (reader.Read())
            {
                if (Number(2) != buses.Count || !Guid.TryParseExact(reader[0] as string, "D", out var id))
                    throw new InvalidDataException("总线标识或排序无效。");
                BusEndpoint endpoint = reader[3] switch
                {
                    "Serial" when reader.IsDBNull(10) && reader.IsDBNull(11) =>
                        new SerialEndpoint(reader.GetString(4), Number(5), Number(6), (SerialParity)Number(7),
                            Number(8), (SerialFlowControl)Number(9)),
                    "TcpClient" when Enumerable.Range(4, 6).All(reader.IsDBNull) =>
                        new TcpClientEndpoint(reader.GetString(10), Number(11)),
                    _ => throw new InvalidDataException("总线连接类型与参数不匹配。")
                };
                buses.Add(new BusDefinition(id, reader.GetString(1), endpoint, new BusTimeouts(Number(12), Number(13), Number(14))));
            }
            BusDefinition.Validate(buses);
            return buses.AsReadOnly();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidCastException
            or OverflowException or DataException or SqliteException { SqliteErrorCode: 1 })
        {
            throw new InvalidDataException($"项目总线配置无效：{ex.Message}", ex);
        }
    }

    public static void ReplaceBuses(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<BusDefinition> buses)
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
}
