using System.Diagnostics;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Runs;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Application.Devices;

/// <summary>仿真入口：单虚拟设备驱动全部通道。</summary>
public static class Simulation
{
    private const double MaxVolts = 1000;
    private const double Ohms = 10;

    /// <summary>配方没有填写设定值时使用。</summary>
    public static IReadOnlyDictionary<Quantity, double> Setpoints { get; } =
        new Dictionary<Quantity, double> { [Quantity.Voltage] = 12 };

    /// <summary>按配方参数换算虚拟设备的电压和电流。</summary>
    public static IReadOnlyDictionary<Quantity, double> SetpointsOf(RunPack pack, ChannelFunction function)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var volts = pack.Supply.GetValueOrDefault(StepParameters.VoltageKey)?.Number ?? Setpoints[Quantity.Voltage];
        if (function != ChannelFunction.Load || pack.Load.GetValueOrDefault(StepParameters.LoadValueKey)?.Number is not { } value)
            return new Dictionary<Quantity, double> { [Quantity.Voltage] = volts };

        var (loadVolts, amps) = pack.Load.GetValueOrDefault(StepParameters.LoadModeKey)?.Text switch
        {
            "CV" => (value, value / Ohms),
            "CP" => (volts, value / volts),
            "CR" => (volts, volts / value),
            _ => (volts, value)
        };
        return new Dictionary<Quantity, double> { [Quantity.Voltage] = loadVolts, [Quantity.Current] = amps };
    }

    /// <summary>开始一次仿真，所有输出从关闭开始。</summary>
    public static ChannelRuntime Start(IEnumerable<Guid> channels, BlackBox.IBlackBoxRecorder? blackBox = null)
    {
        var ids = channels.ToArray();
        var driver = new Driver(ids.Length);
        var device = new DeviceDefinition(Guid.CreateVersion7(), "仿真设备", Guid.Empty, driver.Model, "");
        var bindings = ids.Select((id, index) => new ChannelBinding(id, device.Id, index + 1));
        return new ChannelRuntime(ids,
            publish => new BusWorker(new IdlePipe(), [device], bindings, [driver], publish,
                interval: TimeSpan.FromMilliseconds(200), quiet: TimeSpan.Zero),
            staleAfter: TimeSpan.FromSeconds(2), settleWithin: TimeSpan.FromSeconds(2), blackBox);
    }

    private sealed class Driver(int lineCount) : IDeviceDriver
    {
        public string Model => "simulation";
        public int LineCount => lineCount;

        public ValueTask<IDevice> AttachAsync(IBytePipe pipe, string address, CancellationToken cancellationToken) =>
            new(new Device(lineCount));
    }

    /// <summary>虚拟设备，没给电流时按 10 Ω 负载计算。</summary>
    private sealed class Device(int lineCount) : IDevice
    {
        private sealed class Line
        {
            public bool OutputOn;
            public double Setpoint;
            public double? Amps;
            public double Volts;
            public double Celsius = 25;
        }

        private readonly Line[] _lines = [.. Enumerable.Range(0, lineCount).Select(_ => new Line())];
        private long _lastRead = Stopwatch.GetTimestamp();

        public ValueTask<IReadOnlyList<LineSample>> ReadAsync(CancellationToken cancellationToken)
        {
            var approach = 1 - Math.Exp(-Stopwatch.GetElapsedTime(_lastRead).TotalSeconds / 0.3);
            _lastRead = Stopwatch.GetTimestamp();
            return new(_lines.Select((line, index) =>
            {
                line.Volts += ((line.OutputOn ? line.Setpoint : 0) - line.Volts) * approach;
                line.Celsius += ((line.OutputOn ? 45 : 25) - line.Celsius) * approach;
                return new LineSample(index + 1, line.OutputOn, new Dictionary<Quantity, double>
                {
                    [Quantity.Voltage] = line.Volts,
                    // 电流跟着电压一起升降。
                    [Quantity.Current] = line is { Amps: { } amps, Setpoint: > 0 } ? amps * line.Volts / line.Setpoint : line.Volts / Ohms,
                    [Quantity.Temperature] = line.Celsius
                });
            }).ToArray());
        }

        public ValueTask ApplyAsync(LineTarget target, CancellationToken cancellationToken)
        {
            var line = _lines[target.Line - 1];
            if (target.OutputOn)
            {
                if (!target.Setpoints.TryGetValue(Quantity.Voltage, out var volts) || volts is not (>= 0 and <= MaxVolts))
                    throw new DeviceRejectedException($"仿真设备只接受 0 到 {MaxVolts} V 的电压设定值。");
                double? amps = target.Setpoints.TryGetValue(Quantity.Current, out var value) ? value : null;
                if (amps is not (null or >= 0 and < double.PositiveInfinity))
                    throw new DeviceRejectedException("仿真设备的电流设定值不能为负数或无效值。");
                (line.Setpoint, line.Amps) = (volts, amps);
            }
            line.OutputOn = target.OutputOn;
            return default;
        }
    }

    /// <summary>供仿真调度复用的空字节管道。</summary>
    private sealed class IdlePipe : IBytePipe
    {
        public CancellationToken Closed => CancellationToken.None;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) => default;
        public ValueTask DisposeAsync() => default;
    }
}
