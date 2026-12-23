using System.Diagnostics;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Drivers;

/// <summary>单次寄存器读取测试结果与原始报文。</summary>
public sealed record ProbeResult(IReadOnlyList<ushort> Values, string? Error, byte[] Sent, byte[] Received, TimeSpan Elapsed);

/// <summary>只读 Modbus D 寄存器线路探测。</summary>
public static class RegisterProbe
{
    /// <summary>Easy D0-D7999 对应保持寄存器 0-7999。</summary>
    public const int MaxRegister = 7999;

    /// <summary>未连接时临时打开，已连接时读完恢复。</summary>
    public static async Task<ProbeResult> ReadAsync(IConnectionManager manager, DeviceDefinition device, int start, int count,
        CancellationToken cancellationToken)
    {
        _ = CheckRequest(device, start, count);
        // 离开界面线程，收发不受界面繁忙影响。
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        var wasConnected = manager.GetSnapshot(device.BusId).State == BusState.Connected;
        if ((await manager.TryConnectAsync(device.BusId, cancellationToken)).Failure is { } failure)
            return new ProbeResult([], failure.Message, [], [], TimeSpan.Zero);

        IBytePipe pipe;
        try { pipe = manager.Acquire(device.BusId); }
        catch (InvalidOperationException ex) { return new ProbeResult([], ex.Message, [], [], TimeSpan.Zero); }

        try { return await ReadAsync(pipe, device, start, count, cancellationToken); }
        finally
        {
            await pipe.DisposeAsync();
            if (wasConnected) await manager.TryConnectAsync(device.BusId, CancellationToken.None);
        }
    }

    /// <summary>在已占用的总线上读取，不改变连接。</summary>
    public static async Task<ProbeResult> ReadAsync(IBytePipe shared, DeviceDefinition device, int start, int count,
        CancellationToken cancellationToken)
    {
        var station = CheckRequest(device, start, count);
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var pipe = new Recorder(shared);
        var started = Stopwatch.GetTimestamp();
        ProbeResult Result(ushort[] values, string? error) =>
            new(values, error, [.. pipe.Sent], [.. pipe.Received], Stopwatch.GetElapsedTime(started));
        try
        {
            return Result(await new ModbusRtu(pipe, station).ReadAsync((ushort)start, (ushort)count, cancellationToken), null);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidDataException or DeviceRejectedException)
        {
            return Result([], ex switch
            {
                DeviceRejectedException => $"从站 {station} 有应答，线路已经通了，但它拒绝读取这个地址。{ex.Message}",
                TimeoutException when pipe.Received.Count == 0 =>
                    $"从站 {station} 没有应答。请检查接线和从站号，确认模块正在运行，并且它的串口已设为 Modbus-RTU 从站、波特率与总线一致。",
                TimeoutException or InvalidDataException => "收到了数据，但不是有效的应答。请检查波特率、数据位、校验和停止位是否与模块一致。",
                _ => ex.Message
            });
        }
    }

    /// <summary>读 D0 确认模块在线，被拒绝也算有应答。</summary>
    public static async Task PingAsync(IBytePipe pipe, DeviceDefinition device, CancellationToken cancellationToken)
    {
        try { await new ModbusRtu(pipe, CheckRequest(device, 0, 1)).ReadAsync(0, 1, cancellationToken); }
        catch (DeviceRejectedException ex) { Trace.WriteLine($"模块“{device.Name}”已应答，但拒绝读取 D0：{ex.Message}"); }
    }

    private static byte CheckRequest(DeviceDefinition device, int start, int count)
    {
        if (start is < 0 or > MaxRegister || count is < 1 or > ModbusRtu.MaxRead || start + count - 1 > MaxRegister)
            throw new ArgumentException($"寄存器应在 D0 至 D{MaxRegister} 之间，一次最多读 {ModbusRtu.MaxRead} 个。");
        return byte.TryParse(device.Address, out var station) ? station
            : throw new ArgumentException("这个型号没有从站号，不支持读取测试。");
    }

    private sealed class Recorder(IBytePipe pipe) : IBytePipe
    {
        public readonly List<byte> Sent = [];
        public readonly List<byte> Received = [];
        public CancellationToken Closed => pipe.Closed;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await pipe.ReadAsync(buffer, cancellationToken);
            Received.AddRange(buffer.Span[..count]);
            return count;
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            Sent.AddRange(data.Span);
            return pipe.WriteAsync(data, cancellationToken);
        }

        public ValueTask DisposeAsync() => pipe.DisposeAsync();
    }
}
