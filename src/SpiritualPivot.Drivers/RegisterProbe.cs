using System.Diagnostics;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Drivers;

/// <summary>一次读取测试的结果。Error 为 null 表示读到了值。收发的原始字节用于排查线路。</summary>
public sealed record ProbeResult(IReadOnlyList<ushort> Values, string? Error, byte[] Sent, byte[] Received, TimeSpan Elapsed);

/// <summary>
/// 读取测试：向总线上的一个模块读一次 D 寄存器，用来确认接线、参数和从站号。
/// 只读不写，也不要求模块里有专门的程序。
/// </summary>
public static class RegisterProbe
{
    /// <summary>汇川 Easy 系列的 D0 至 D7999 对应保持寄存器 0 至 7999。</summary>
    public const int MaxRegister = 7999;

    /// <summary>总线没有连接时临时打开。读完释放管道，连接随之断开；原来已经连接的，再连回去。</summary>
    public static async Task<ProbeResult> ReadAsync(IConnectionManager manager, DeviceDefinition device, int start, int count,
        CancellationToken cancellationToken)
    {
        if (start is < 0 or > MaxRegister || count is < 1 or > ModbusRtu.MaxRead || start + count - 1 > MaxRegister)
            throw new ArgumentException($"寄存器应在 D0 至 D{MaxRegister} 之间，一次最多读 {ModbusRtu.MaxRead} 个。");
        if (!byte.TryParse(device.Address, out var station)) throw new ArgumentException("这个型号没有从站号，不支持读取测试。");
        // 离开界面线程，收发不受界面繁忙影响。
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        var wasConnected = manager.GetSnapshot(device.BusId).State == BusState.Connected;
        if ((await manager.TryConnectAsync(device.BusId, cancellationToken)).Failure is { } failure)
            return new ProbeResult([], failure.Message, [], [], TimeSpan.Zero);

        Recorder pipe;
        try { pipe = new Recorder(manager.Acquire(device.BusId)); }
        catch (InvalidOperationException ex) { return new ProbeResult([], ex.Message, [], [], TimeSpan.Zero); }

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
        finally
        {
            await pipe.DisposeAsync();
            if (wasConnected) await manager.TryConnectAsync(device.BusId, CancellationToken.None);
        }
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
