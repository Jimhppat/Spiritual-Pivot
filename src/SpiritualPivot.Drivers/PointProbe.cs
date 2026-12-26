using System.Diagnostics;
using DeviceLibrary;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Drivers;

/// <summary>单次读取测试的结果与原始报文，位点位为 0 或 1。</summary>
/// <param name="IsRejected">模块在线，但拒绝读取。</param>
public sealed record ProbeResult(
    IReadOnlyList<ushort> Values, string? Error, byte[] Sent, byte[] Received, TimeSpan Elapsed, bool IsRejected = false);

/// <summary>通过驱动只读 PLC 点位，用来核对线路。</summary>
public static class PointProbe
{
    /// <summary>一次最多读取的点位数量。</summary>
    public const int MaxCount = 125;

    /// <summary>未连接时临时打开，已连接时读完恢复。</summary>
    public static async Task<ProbeResult> ReadAsync(DriverLibrary drivers, IConnectionManager manager, DeviceDefinition device,
        PointArea area, int start, int count, CancellationToken cancellationToken)
    {
        CheckRange(area, start, count);
        try
        {
            return await manager.UseAsync(device.BusId,
                pipe => ReadAsync(drivers, pipe, device, area, start, count, cancellationToken), cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException and not ObjectDisposedException)
        {
            return new ProbeResult([], ex.Message, [], [], TimeSpan.Zero);
        }
    }

    /// <summary>在已占用的总线上读取，不改变连接。</summary>
    public static async Task<ProbeResult> ReadAsync(DriverLibrary drivers, IBytePipe shared, DeviceDefinition device,
        PointArea area, int start, int count, CancellationToken cancellationToken)
    {
        CheckRange(area, start, count);
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var channel = new Recorder(shared);
        var started = Stopwatch.GetTimestamp();
        ProbeResult Result(ushort[] values, string? error) =>
            new(values, error, [.. channel.Sent], [.. channel.Received], Stopwatch.GetElapsedTime(started));
        try
        {
            var plc = await drivers.OpenPlcAsync(channel, device, cancellationToken);
            return Result(area.IsBit
                ? [.. (await plc.ReadBitsAsync(area.Name, start, count, cancellationToken)).Select(bit => (ushort)(bit ? 1 : 0))]
                : await plc.ReadWordsAsync(area.Name, start, count, cancellationToken), null);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidDataException or DeviceLibrary.DeviceRejectedException
                or ObjectDisposedException
            || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // 关闭刚开始时管道先失效，Closed 稍后才触发。
            var closed = ex is ObjectDisposedException || shared.Closed.IsCancellationRequested;
            return Result([], Describe(ex, device.Address, closed, channel.Received.Count > 0)) with
            {
                IsRejected = !closed && ex is DeviceLibrary.DeviceRejectedException
            };
        }
    }

    private static string Describe(Exception error, string station, bool closed, bool received) => error switch
    {
        _ when closed => "总线已断开，读取没有完成。",
        DeviceLibrary.DeviceRejectedException => $"从站 {station} 有应答，线路已经通了，但它拒绝读取这个地址。{error.Message}",
        InvalidDataException => BadReply,
        TimeoutException or OperationCanceledException => received ? BadReply
            : $"从站 {station} 没有应答。请检查接线和从站号，确认模块正在运行，并且它的通信设置与总线一致。",
        _ => error.Message
    };

    private const string BadReply = "收到了数据，但不是有效的应答。请检查波特率、数据位、校验和停止位是否与模块一致。";

    private static void CheckRange(PointArea area, int start, int count)
    {
        if (count is < 1 or > MaxCount || start < 0 || start > area.LastFor(count))
            throw new ArgumentException($"点位应在 {area.Name}0 至 {area.Name}{area.Last} 之间，一次最多读 {MaxCount} 个。");
        if (start % area.Step != 0) throw new ArgumentException($"{area.Name} 的编号应为 {area.Step} 的倍数。");
    }

    /// <summary>记下原始收发字节，供日志排查。</summary>
    internal sealed class Recorder(IBytePipe pipe) : IByteChannel
    {
        public readonly List<byte> Sent = [];
        public readonly List<byte> Received = [];

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            var count = await pipe.ReadAsync(buffer, cancellationToken);
            Received.AddRange(buffer.Span[..count]);
            return count;
        }

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(pipe.Closed.IsCancellationRequested, pipe);
            var before = Sent.Count;
            Sent.AddRange(data.Span);
            try { await pipe.WriteAsync(data, cancellationToken).ConfigureAwait(false); }
            catch (ObjectDisposedException)
            {
                Sent.RemoveRange(before, Sent.Count - before);
                throw;
            }
        }
    }
}
