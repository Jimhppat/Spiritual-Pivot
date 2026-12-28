using System.Collections.Concurrent;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>多总线并发 Actor 隔离、重复通道校验、事件推流与幂等释放测试。</summary>
public sealed class MultiBusChannelRuntimeTests
{
    private static readonly IReadOnlyDictionary<Quantity, double> NoSetpoints = new Dictionary<Quantity, double>();

    [Fact]
    public async Task CrossBusStallAndFault_DoNotBlockHealthyBusReadingsOrTargets()
    {
        var chStalled = Guid.CreateVersion7();
        var chHealthy = Guid.CreateVersion7();
        var stallGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalledDriver = new ControlledDriver("stalled", _ => stallGate.Task);
        var healthyDriver = new ControlledDriver("healthy");
        var devA = new DeviceDefinition(Guid.CreateVersion7(), "卡住设备", Guid.CreateVersion7(), stalledDriver.Model, "1");
        var devB = new DeviceDefinition(Guid.CreateVersion7(), "正常设备", Guid.CreateVersion7(), healthyDriver.Model, "1");

        var second = TimeSpan.FromSeconds(5);
        await using var runtime = new ChannelRuntime(
            [chStalled, chHealthy],
            publish =>
            [
                new BusWorker(new IdlePipe(), [devA], [new(chStalled, devA.Id, 1)], [stalledDriver], publish, TimeSpan.FromMilliseconds(10), TimeSpan.Zero),
                new BusWorker(new IdlePipe(), [devB], [new(chHealthy, devB.Id, 1)], [healthyDriver], publish, TimeSpan.FromMilliseconds(10), TimeSpan.Zero)
            ],
            staleAfter: second,
            settleWithin: second);

        // 总线 A 卡死在 ReadAsync，总线 B 独立完成采样与开关控制。
        await Until(() => runtime.GetPhase(chHealthy) == ChannelPhase.Idle);
        runtime.Request(new ChannelTarget(chHealthy, true, Simulation.Setpoints));
        await Until(() => runtime.GetPhase(chHealthy) == ChannelPhase.Running);
        runtime.Request(new ChannelTarget(chHealthy, false, NoSetpoints));
        await Until(() => runtime.GetPhase(chHealthy) == ChannelPhase.Idle);
        Assert.Equal(ChannelPhase.Unknown, runtime.GetPhase(chStalled));

        // 同样验证总线 A 持续报错时不影响总线 B。
        var failingDriver = new ControlledDriver("failing", _ => Task.FromException(new IOException("链路故障")));
        var devFail = new DeviceDefinition(Guid.CreateVersion7(), "故障设备", Guid.CreateVersion7(), failingDriver.Model, "1");
        var chFail = Guid.CreateVersion7();
        var chOk = Guid.CreateVersion7();
        var okDriver = new ControlledDriver("ok");
        var devOk = new DeviceDefinition(Guid.CreateVersion7(), "健康设备", Guid.CreateVersion7(), okDriver.Model, "1");

        await using var faultRuntime = new ChannelRuntime(
            [chFail, chOk],
            publish =>
            [
                new BusWorker(new IdlePipe(), [devFail], [new(chFail, devFail.Id, 1)], [failingDriver], publish, TimeSpan.FromMilliseconds(10), TimeSpan.Zero),
                new BusWorker(new IdlePipe(), [devOk], [new(chOk, devOk.Id, 1)], [okDriver], publish, TimeSpan.FromMilliseconds(10), TimeSpan.Zero)
            ],
            staleAfter: second,
            settleWithin: second);

        await Until(() => faultRuntime.GetPhase(chFail) == ChannelPhase.Lost && faultRuntime.GetPhase(chOk) == ChannelPhase.Idle);
        faultRuntime.Request(new ChannelTarget(chOk, true, Simulation.Setpoints));
        await Until(() => faultRuntime.GetPhase(chOk) == ChannelPhase.Running);
    }

    [Fact]
    public void DuplicateOrUndeclaredBusChannels_FailFastBeforeStartingWorkers()
    {
        var ch1 = Guid.CreateVersion7();
        var chUndeclared = Guid.CreateVersion7();
        var driver = new ControlledDriver("psu");
        var devA = new DeviceDefinition(Guid.CreateVersion7(), "电源A", Guid.CreateVersion7(), driver.Model, "1");
        var devB = new DeviceDefinition(Guid.CreateVersion7(), "电源B", Guid.CreateVersion7(), driver.Model, "2");
        var second = TimeSpan.FromSeconds(2);

        // 两条总线声明同一通道 -> 启动前直接抛出 InvalidOperationException。
        Assert.Throws<InvalidOperationException>(() => new ChannelRuntime(
            [ch1],
            publish =>
            [
                new BusWorker(new IdlePipe(), [devA], [new(ch1, devA.Id, 1)], [driver], publish, second, TimeSpan.Zero),
                new BusWorker(new IdlePipe(), [devB], [new(ch1, devB.Id, 1)], [driver], publish, second, TimeSpan.Zero)
            ],
            second, second));
        Assert.Equal(0, driver.AttachCount);

        // 总线绑定了未在 channels 中声明的通道 -> 启动前直接抛出 ArgumentException。
        Assert.Throws<ArgumentException>(() => new ChannelRuntime(
            [ch1],
            publish =>
            [
                new BusWorker(new IdlePipe(), [devA], [new(chUndeclared, devA.Id, 1)], [driver], publish, second, TimeSpan.Zero)
            ],
            second, second));
        Assert.Equal(0, driver.AttachCount);
    }

    [Fact]
    public async Task OnSampleCallback_PushesFreshCrossBusSamples_IgnoresStale_AndSurvivesExceptions()
    {
        var chA = Guid.CreateVersion7();
        var chB = Guid.CreateVersion7();
        var driverA = new ControlledDriver("a");
        var driverB = new ControlledDriver("b");
        var devA = new DeviceDefinition(Guid.CreateVersion7(), "A", Guid.CreateVersion7(), driverA.Model, "1");
        var devB = new DeviceDefinition(Guid.CreateVersion7(), "B", Guid.CreateVersion7(), driverB.Model, "1");

        Action<ChannelReport>? capturedPublish = null;
        var seen = new ConcurrentBag<ChannelSample>();
        var threwOnce = 0;

        await using var runtime = new ChannelRuntime(
            [chA, chB],
            publish =>
            {
                capturedPublish = publish;
                return
                [
                    new BusWorker(new IdlePipe(), [devA], [new(chA, devA.Id, 1)], [driverA], publish, TimeSpan.FromMilliseconds(10), TimeSpan.Zero),
                    new BusWorker(new IdlePipe(), [devB], [new(chB, devB.Id, 1)], [driverB], publish, TimeSpan.FromMilliseconds(10), TimeSpan.Zero)
                ];
            },
            staleAfter: TimeSpan.FromSeconds(5),
            settleWithin: TimeSpan.FromSeconds(5),
            onSample: sample =>
            {
                if (Interlocked.Exchange(ref threwOnce, 1) == 0) throw new InvalidOperationException("模拟订阅方异常");
                seen.Add(sample);
            });

        await Until(() => seen.Any(s => s.ChannelId == chA) && seen.Any(s => s.ChannelId == chB));

        // 推送一条早于最新采样时间的乱序旧采样，不应触发 onSample。
        var staleTime = runtime[chA].LastSample!.At.AddSeconds(-30);
        capturedPublish!(new ChannelSample(chA, staleTime, true, new Dictionary<Quantity, double> { [Quantity.Voltage] = 99 }));
        await Until(() => seen.Count(s => s.ChannelId == chA) >= 3);
        Assert.DoesNotContain(seen, s => s.ChannelId == chA && s.At == staleTime);
    }

    [Fact]
    public async Task ConcurrentDispose_DrainsFinalLostReportsAcrossAllBuses_AndRejectsLaterRequests()
    {
        var chA = Guid.CreateVersion7();
        var chB = Guid.CreateVersion7();
        var driverA = new ControlledDriver("a");
        var driverB = new ControlledDriver("b");
        var devA = new DeviceDefinition(Guid.CreateVersion7(), "A", Guid.CreateVersion7(), driverA.Model, "1");
        var devB = new DeviceDefinition(Guid.CreateVersion7(), "B", Guid.CreateVersion7(), driverB.Model, "1");
        var second = TimeSpan.FromSeconds(5);

        var runtime = new ChannelRuntime(
            [chA, chB],
            publish =>
            [
                new BusWorker(new IdlePipe(), [devA], [new(chA, devA.Id, 1)], [driverA], publish, TimeSpan.FromMilliseconds(10), TimeSpan.Zero),
                new BusWorker(new IdlePipe(), [devB], [new(chB, devB.Id, 1)], [driverB], publish, TimeSpan.FromMilliseconds(10), TimeSpan.Zero)
            ],
            second, second);

        await Until(() => runtime.GetPhase(chA) == ChannelPhase.Idle && runtime.GetPhase(chB) == ChannelPhase.Idle);

        await Task.WhenAll(runtime.DisposeAsync().AsTask(), runtime.DisposeAsync().AsTask());
        await runtime.DisposeAsync();

        Assert.Equal(ChannelPhase.Lost, runtime.GetPhase(chA));
        Assert.Equal(ChannelPhase.Lost, runtime.GetPhase(chB));
        Assert.Throws<InvalidOperationException>(() => runtime.Request(new ChannelTarget(chA, true, Simulation.Setpoints)));
        Assert.Throws<InvalidOperationException>(() => runtime.Request(new ChannelTarget(chB, true, Simulation.Setpoints)));
    }

    private sealed class IdlePipe : IBytePipe
    {
        public CancellationToken Closed => CancellationToken.None;
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => default;
        public ValueTask DisposeAsync() => default;
    }

    private sealed class ControlledDriver(string model, Func<CancellationToken, Task>? beforeRead = null) : IDeviceDriver, IDevice
    {
        private int _attachCount;
        private volatile bool _on;
        public int AttachCount => Volatile.Read(ref _attachCount);
        public string Model { get; } = model;
        public int LineCount => 1;

        public ValueTask<IDevice> AttachAsync(IBytePipe pipe, string address, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attachCount);
            return new ValueTask<IDevice>(this);
        }

        public async ValueTask<IReadOnlyList<LineSample>> ReadAsync(CancellationToken cancellationToken)
        {
            if (beforeRead is not null) await beforeRead(cancellationToken).WaitAsync(cancellationToken);
            return [new LineSample(1, _on, new Dictionary<Quantity, double> { [Quantity.Voltage] = _on ? 12 : 0 })];
        }

        public ValueTask ApplyAsync(LineTarget target, CancellationToken cancellationToken)
        {
            _on = target.OutputOn;
            return default;
        }
    }

    private static async Task Until(Func<bool> reached)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!reached()) await Task.Delay(10, limit.Token);
    }
}
