using System.Diagnostics;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Persistence;

/// <summary>旧项目挂在通道上的点位绑定，转成点位的启停功能。</summary>
internal static class LegacyPointBindings
{
    private const string TableName = "ChannelPoints";

    public static bool Exists(SqliteConnection connection, SqliteTransaction? transaction) =>
        SqliteDatabase.TableExists(connection, transaction, TableName);

    /// <summary>开始写 1、停止写 0 的转成启停，其余无法表示。</summary>
    public static IReadOnlyList<PlcPoint> Apply(SqliteConnection connection, SqliteTransaction? transaction, IReadOnlyList<PlcPoint> points)
    {
        if (!Exists(connection, transaction)) return points;
        var rows = connection.Query<BindingRecord>(
            "SELECT DeviceId, Area, Number, OnStart, OnStop FROM ChannelPoints;", transaction: transaction)
            .ToDictionary(row => (row.DeviceId, row.Area, row.Number));
        return Array.AsReadOnly(points.Select(point =>
        {
            if (!rows.TryGetValue((point.DeviceId, point.Area, point.Number), out var row)) return point;
            var next = point with { Function = PointFunction.StartStop };
            if (PointFunctions.Misfit(next) is null && PointFunctions.StartOf(next)!.Name == row.OnStart &&
                PointFunctions.StopOf(next)!.Name == row.OnStop) return next;
            Trace.TraceWarning("[SpiritualPivot] 点位 {0}“{1}”的旧绑定（开始写“{2}”，停止写“{3}”）不能转成启停，保存后不再保留。",
                point.Address, point.Name, row.OnStart, row.OnStop);
            return point;
        }).ToArray());
    }

    /// <summary>点位已带上功能，旧表不再需要。</summary>
    public static void Drop(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (Exists(connection, transaction))
            connection.Execute("DELETE FROM ChannelPoints; DROP TABLE ChannelPoints;", transaction: transaction);
    }

    private sealed class BindingRecord
    {
        public Guid DeviceId { get; init; }
        public string Area { get; init; } = string.Empty;
        public int Number { get; init; }
        public string OnStart { get; init; } = string.Empty;
        public string OnStop { get; init; } = string.Empty;
    }
}
