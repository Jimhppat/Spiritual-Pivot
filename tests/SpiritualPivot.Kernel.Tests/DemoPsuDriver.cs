using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>
/// 编写驱动时的参考，设备是虚构的：两路程控电源，Modbus RTU，站号 1 至 247。
/// 每路占 8 个寄存器：0 设定电压（0.01 V）、1 输出开关、4 实测电压（0.01 V）、5 实测电流（mA）、6 温度（0.1 ℃，有符号）。
/// </summary>
internal sealed class DemoPsuDriver : IDeviceDriver
{
    public const ushort IdentityRegister = 0x100;
    public const ushort Identity = 0x5032;
    public string Model => "demo-psu2";
    public int LineCount => 2;

    public async ValueTask<IDevice> AttachAsync(IBytePipe pipe, string address, CancellationToken cancellationToken)
    {
        if (!byte.TryParse(address, out var unit) || unit is 0 or > 247)
            throw new ArgumentException("站号应为 1 至 247。", nameof(address));
        var modbus = new ModbusRtu(pipe, unit);
        if ((await modbus.ReadAsync(IdentityRegister, 1, cancellationToken))[0] != Identity)
            throw new InvalidDataException($"站号 {unit} 上不是 {Model}。");
        return new Device(modbus, LineCount);
    }

    private sealed class Device(ModbusRtu modbus, int lines) : IDevice
    {
        public async ValueTask<IReadOnlyList<LineSample>> ReadAsync(CancellationToken cancellationToken)
        {
            var r = await modbus.ReadAsync(0, (ushort)(lines * 8), cancellationToken);
            return [.. Enumerable.Range(0, lines).Select(i => new LineSample(i + 1, r[i * 8 + 1] != 0,
                new Dictionary<Quantity, double>
                {
                    [Quantity.Voltage] = r[i * 8 + 4] / 100.0,
                    [Quantity.Current] = r[i * 8 + 5] / 1000.0,
                    [Quantity.Temperature] = (short)r[i * 8 + 6] / 10.0
                }))];
        }

        public async ValueTask ApplyAsync(LineTarget target, CancellationToken cancellationToken)
        {
            var start = (ushort)((target.Line - 1) * 8);
            if (target.OutputOn)
            {
                // 缺项时不能沿用设备里的旧设定。用 not 判断范围，NaN 也会被拒绝。
                if (target.Setpoints.Count != 1 || !target.Setpoints.TryGetValue(Quantity.Voltage, out var volts) ||
                    volts is not (>= 0 and <= 60))
                    throw new DeviceRejectedException("只接受 0 至 60 V 的电压设定。");
                await modbus.WriteAsync(start, (ushort)Math.Round(volts * 100), cancellationToken);
            }
            await modbus.WriteAsync((ushort)(start + 1), (ushort)(target.OutputOn ? 1 : 0), cancellationToken);
        }
    }
}

internal sealed class ModbusRtu(IBytePipe pipe, byte unit)
{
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
