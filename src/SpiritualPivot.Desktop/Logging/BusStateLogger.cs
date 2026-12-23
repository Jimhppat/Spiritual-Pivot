using Serilog;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop.Logging;

/// <summary>按级别去重记录总线连接状态与故障。</summary>
internal sealed class BusStateLogger(ILogger logger, IEnumerable<BusDefinition> buses, IBlackBoxRecorder? blackBox = null)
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
                blackBox?.Record(BlackBoxCategory.Bus, BlackBoxSeverity.Info, "Bus.Connected", "总线已连接", next.BusId, name);
                break;
            case BusState.Disconnected:
                logger.Information("总线“{Bus}”已断开", name);
                blackBox?.Record(BlackBoxCategory.Bus, BlackBoxSeverity.Info, "Bus.Disconnected", "总线已断开", next.BusId, name);
                break;
            case BusState.Faulted:
                var context = logger.ForContext("BusId", next.BusId).ForContext("Generation", next.Generation)
                    .ForContext("ErrorCode", next.Failure?.Code.ToString());
                var isFault = next.ReleasePending || next.Failure?.Code == ConnectionErrorCode.Unknown ||
                    _connected.GetValueOrDefault(next.BusId) == next.Generation;
                if (isFault)
                    context.Error(next.Failure?.Cause, "总线“{Bus}”故障：{Reason}", name, next.LastError);
                else
                    context.Warning(next.Failure?.Cause, "总线“{Bus}”故障：{Reason}", name, next.LastError);
                blackBox?.Record(BlackBoxCategory.Bus, isFault ? BlackBoxSeverity.Fault : BlackBoxSeverity.Warning,
                    "Bus.Faulted", next.LastError ?? "总线故障", next.BusId, name);
                break;
        }
    }

    private static Dictionary<Guid, string> ToNames(IEnumerable<BusDefinition> buses) =>
        buses.ToDictionary(bus => bus.Id, bus => bus.Name);
}
