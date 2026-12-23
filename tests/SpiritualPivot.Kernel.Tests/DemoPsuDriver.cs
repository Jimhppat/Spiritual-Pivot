using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Drivers;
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
