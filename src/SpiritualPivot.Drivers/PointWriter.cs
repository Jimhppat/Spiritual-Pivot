using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Drivers;

/// <summary>按点位表写入 PLC 并读回核对，不自动重发。</summary>
internal static class PointWriter
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan RecoveryLimit = TimeSpan.FromSeconds(2);

    // 排队太久的命令不再执行，避免设备过一会儿突然动作。
    private static readonly TimeSpan TurnLimit = TimeSpan.FromSeconds(5);

    public static async Task<PointWriteResult> WriteAsync(
        IBusCommunicationService service, DriverLibrary drivers, DeviceDefinition device, PlcPoint point, PointPreset command)
    {
        var area = drivers.AreasOf(device).FirstOrDefault(item => item.Name == point.Area);
        if (area is null || PointTable.Misfit(point, [area]) is not null || !PointControl.Allows(point, command))
            throw new InvalidOperationException($"点位 {point.Address} 不能下发“{command.Name}”。");

        using var turn = new CancellationTokenSource(TurnLimit);
        try
        {
            return await service.RunExclusiveAsync(device.BusId, pipe => pipe is null
                ? throw new InvalidOperationException("总线没有打开，请先开机，或在“连接管理”中连接。")
                : WriteAsync(drivers, pipe, device, area, point, command), turn.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (turn.IsCancellationRequested)
        {
            throw new InvalidOperationException("总线正忙，没有下发。", ex);
        }
    }

    private static async Task<PointWriteResult> WriteAsync(DriverLibrary drivers, IBytePipe pipe, DeviceDefinition device,
        PointArea area, PlcPoint point, PointPreset command)
    {
        var channel = new PointProbe.Recorder(pipe);
        var reply = PointReply.NotSent;
        PointWriteResult Result(bool confirmed, string message) => new(confirmed, reply, message, [.. channel.Sent], [.. channel.Received]);

        // 先丢弃迟到的应答，避免当成这次的。
        try { await SilenceAsync(pipe).ConfigureAwait(false); }
        catch (IOException ex) { return Result(false, $"没有下发：{ex.Message}"); }

        reply = PointReply.Missing;
        try
        {
            var plc = await drivers.OpenPlcAsync(channel, device, CancellationToken.None).ConfigureAwait(false);
            await (area.IsBit
                ? plc.WriteBitsAsync(area.Name, point.Number, [command.Value != 0], CancellationToken.None)
                : plc.WriteWordsAsync(area.Name, point.Number, [unchecked((ushort)command.Value)], CancellationToken.None)).ConfigureAwait(false);
            reply = PointReply.Accepted;
        }
        catch (DeviceLibrary.DeviceRejectedException ex)
        {
            reply = PointReply.Rejected;
            return Result(false, $"没有执行。{ex.Message}");
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidDataException or ObjectDisposedException or OperationCanceledException)
        {
            if (channel.Sent.Count == 0)
            {
                if (ex is ObjectDisposedException || pipe.Closed.IsCancellationRequested)
                    throw new ObjectDisposedException(nameof(pipe), ex);
                reply = PointReply.NotSent;
                return Result(false, $"没有下发：{ex.Message}");
            }
            // 可能已经执行，下面读回来判断。
        }

        var answered = reply == PointReply.Accepted;
        var (actual, error) = await ReadBackAsync(drivers, pipe, device, area, point, answered).ConfigureAwait(false);
        if (error is null && actual == command.Name) return Result(true, "读回一致");
        return Result(false, (answered, error) switch
        {
            (true, null) => $"PLC 已应答，但读回的是“{actual}”。请检查 PLC 程序是否接受这个值。",
            (true, _) => $"PLC 已应答，但没有读回来，请核对设备。{error}",
            (false, null) => $"PLC 没有正常应答，读回的是“{actual}”，没有生效。",
            _ => $"PLC 没有正常应答，也没有读回来，不确定有没有执行，请核对设备。{error}"
        });
    }

    private static async Task<(string? Text, string? Error)> ReadBackAsync(DriverLibrary drivers, IBytePipe pipe, DeviceDefinition device,
        PointArea area, PlcPoint point, bool answered)
    {
        try
        {
            if (!answered) await SilenceAsync(pipe).ConfigureAwait(false);
            var result = await PointProbe.ReadAsync(drivers, pipe, device, area, point.Number, 1, CancellationToken.None).ConfigureAwait(false);
            return result.Error is null ? (PointReading.TextOf(point, [.. result.Values]), null) : (null, result.Error);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { return (null, "总线已断开。"); }
    }

    private static Task SilenceAsync(IBytePipe pipe) =>
        BusSilence.WaitAsync(pipe, Quiet, RecoveryLimit, TimeProvider.System, CancellationToken.None);
}
