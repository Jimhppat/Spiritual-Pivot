using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Drivers;

/// <summary>Modbus RTU 主站，一次一问一答，各驱动共用。设备明确拒绝时抛出 <see cref="DeviceRejectedException"/>。</summary>
public sealed class ModbusRtu(IBytePipe pipe, byte unit)
{
    /// <summary>协议规定一次最多读取的保持寄存器数量。</summary>
    public const int MaxRead = 125;

    public async ValueTask<ushort[]> ReadAsync(ushort start, ushort count, CancellationToken token)
    {
        var reply = await ExchangeAsync([unit, 3, (byte)(start >> 8), (byte)start, (byte)(count >> 8), (byte)count], 5 + count * 2, token);
        if (reply[2] != count * 2) throw new InvalidDataException("应答长度不符。");
        return [.. Enumerable.Range(0, count).Select(i => (ushort)(reply[3 + i * 2] << 8 | reply[4 + i * 2]))];
    }

    public async ValueTask WriteAsync(ushort register, ushort value, CancellationToken token)
    {
        byte[] body = [unit, 6, (byte)(register >> 8), (byte)register, (byte)(value >> 8), (byte)value];
        var reply = await ExchangeAsync(body, 8, token);
        if (!reply.AsSpan(0, 6).SequenceEqual(body)) throw new InvalidDataException("写入应答与请求不符。");
    }

    private async ValueTask<byte[]> ExchangeAsync(byte[] body, int length, CancellationToken token)
    {
        await pipe.WriteAsync(Seal(body), token);
        var reply = new byte[Math.Max(length, 5)];
        await FillAsync(reply.AsMemory(0, 2), token);
        if (reply[0] != unit) throw new InvalidDataException($"收到站号 {reply[0]} 的应答，应为 {unit}。");
        var refused = reply[1] == (body[1] | 0x80);
        if (!refused && reply[1] != body[1]) throw new InvalidDataException("应答功能码不符。");
        if (refused) length = 5;
        await FillAsync(reply.AsMemory(2, length - 2), token);
        if (!Seal(reply[..(length - 2)]).AsSpan().SequenceEqual(reply.AsSpan(0, length))) throw new InvalidDataException("应答校验失败。");
        return refused ? throw new DeviceRejectedException($"设备拒绝，异常码 {reply[2]}。") : reply[..length];
    }

    // 管道每次只返回已到达的字节。按剩余长度读，既能拼帧，也不会多读下一帧。
    private async ValueTask FillAsync(Memory<byte> buffer, CancellationToken token)
    {
        while (!buffer.IsEmpty) buffer = buffer[await pipe.ReadAsync(buffer, token)..];
    }

    /// <summary>追加 CRC16，低字节在前。</summary>
    public static byte[] Seal(byte[] body)
    {
        ushort crc = 0xFFFF;
        foreach (var value in body)
        {
            crc ^= value;
            for (var i = 0; i < 8; i++) crc = (ushort)((crc & 1) != 0 ? crc >> 1 ^ 0xA001 : crc >> 1);
        }
        return [.. body, (byte)crc, (byte)(crc >> 8)];
    }
}
