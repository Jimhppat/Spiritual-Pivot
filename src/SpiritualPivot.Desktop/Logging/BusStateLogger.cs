using Serilog;
using SpiritualPivot.Application.Connections;

namespace SpiritualPivot.Desktop.Logging;

/// <summary>按级别去重记录总线连接状态与故障。</summary>
internal sealed class BusStateLogger(ILogger logger, IEnumerable<BusDefinition> buses)
{
    private readonly Dictionary<Guid, BusSnapshot> _last = [];
    private readonly Dictionary<Guid, long> _connected = [];
    private volatile IReadOnlyDictionary<Guid, string> _names = ToNames(buses);

    public void Rename(IEnumerable<BusDefinition> buses) => _names = ToNames(buses);

    public void OnStateChanged(BusSnapshot next)
    {
        var previous = _last.GetValueOrDefault(next.BusId);
        _last[next.BusId] = next;
        if (previous?.Generation == next.Generation && previous.State == next.State && previous.LastError == next.LastError) return;

        var name = _names.GetValueOrDefault(next.BusId) ?? next.BusId.ToString("D");
        switch (next.State)
        {
            case BusState.Connected:
                _connected[next.BusId] = next.Generation;
                logger.Information("总线“{Bus}”已连接", name);
                break;
            case BusState.Disconnected:
                logger.Information("总线“{Bus}”已断开", name);
                break;
            case BusState.Faulted:
                var context = logger.ForContext("BusId", next.BusId).ForContext("Generation", next.Generation)
                    .ForContext("ErrorCode", next.Failure?.Code.ToString());
                if (next.ReleasePending || next.Failure?.Code == ConnectionErrorCode.Unknown ||
                    _connected.GetValueOrDefault(next.BusId) == next.Generation)
                    context.Error(next.Failure?.Cause, "总线“{Bus}”故障：{Reason}", name, next.LastError);
                else
                    context.Warning(next.Failure?.Cause, "总线“{Bus}”故障：{Reason}", name, next.LastError);
                break;
        }
    }

    private static Dictionary<Guid, string> ToNames(IEnumerable<BusDefinition> buses) =>
        buses.ToDictionary(bus => bus.Id, bus => bus.Name);
}
