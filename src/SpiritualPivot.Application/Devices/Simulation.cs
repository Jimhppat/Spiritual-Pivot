using System.Diagnostics;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Application.Devices;

/// <summary>仿真入口：单虚拟设备驱动全部通道。</summary>
public static class Simulation
{
    private const double MaxVolts = 60;

    /// <summary>项目中还没有填写设定值的地方，仿真统一使用这一组。</summary>
    public static IReadOnlyDictionary<Quantity, double> Setpoints { get; } =
        new Dictionary<Quantity, double> { [Quantity.Voltage] = 12 };

    /// <summary>整组校验后只登记虚拟通道目标。</summary>
    public static void Request(ChannelRuntime runtime, ControlPlan plan, bool outputOn)
    {
        if (outputOn && plan.Conflict is { } error) throw new InvalidOperationException(error);
        if (plan.Channels.Count == 0) throw new InvalidOperationException("控制组没有仿真通道。");
        foreach (var id in plan.Channels) _ = runtime[id];
        foreach (var id in plan.Channels) runtime.Request(new(id, outputOn, Setpoints));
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

    /// <summary>带 10 Ω 负载的虚拟电源设备。</summary>
    private sealed class Device(int lineCount) : IDevice
    {
        private sealed class Line
        {
            public bool OutputOn;
            public double Setpoint;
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
                    [Quantity.Current] = line.Volts / 10,
                    [Quantity.Temperature] = line.Celsius
                });
            }).ToArray());
        }

        public ValueTask ApplyAsync(LineTarget target, CancellationToken cancellationToken)
        {
            var line = _lines[target.Line - 1];
            if (target.OutputOn)
            {
                if (target.Setpoints.Count != 1 || !target.Setpoints.TryGetValue(Quantity.Voltage, out var volts) ||
                    volts is not (>= 0 and <= MaxVolts))
                    throw new DeviceRejectedException($"仿真设备只接受 0 到 {MaxVolts} V 的电压设定值。");
                line.Setpoint = volts;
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
