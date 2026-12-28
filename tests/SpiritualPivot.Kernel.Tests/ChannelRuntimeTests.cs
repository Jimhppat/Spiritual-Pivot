using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>运行层规则。仿真经过真实的调度和内核，只有设备是虚拟的。</summary>
public sealed class ChannelRuntimeTests
{
    private static readonly IReadOnlyDictionary<Quantity, double> NoSetpoints = new Dictionary<Quantity, double>();
    private readonly Guid _started = Guid.CreateVersion7();
    private readonly Guid _untouched = Guid.CreateVersion7();

    [Fact]
    public async Task StartAndStop_AreProvenByReadings_AndLeaveOtherChannelsAlone()
    {
        await using var runtime = Simulation.Start([_started, _untouched]);
        await Until(() => runtime.GetPhase(_started) == ChannelPhase.Idle);
        Assert.Null(runtime[_started].Target);

        runtime.Request(new ChannelTarget(_started, true, Simulation.Setpoints));
        await Until(() => runtime.GetPhase(_started) == ChannelPhase.Running);
        await Until(() => Read(runtime, Quantity.Voltage) > 11);
        Assert.InRange(Read(runtime, Quantity.Current), 1.1, 1.2);
        Assert.InRange(Read(runtime, Quantity.Temperature), 40, 45);
        Assert.Equal(ChannelPhase.Idle, runtime.GetPhase(_untouched));

        runtime.Request(new ChannelTarget(_started, false, NoSetpoints));
        await Until(() => runtime.GetPhase(_started) == ChannelPhase.Idle);
        Assert.False(runtime[_started].Target!.OutputOn);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(-1d, null)]
    [InlineData(double.NaN, null)]
    [InlineData(1001d, null)]
    [InlineData(null, 1d)]
    [InlineData(12d, -1d)]
    [InlineData(12d, double.NaN)]
    public async Task UnusableSetpoints_AreRejected_AndTheOutputStaysOff(double? volts, double? amps)
    {
        var setpoints = new Dictionary<Quantity, double>();
        if (volts is { } v) setpoints[Quantity.Voltage] = v;
        if (amps is { } a) setpoints[Quantity.Current] = a;

        await using var runtime = Simulation.Start([_started]);
        runtime.Request(new ChannelTarget(_started, true, setpoints));
        await Until(() => runtime.GetPhase(_started) == ChannelPhase.Rejected);
        Assert.False(Assert.IsType<ChannelSample>(runtime[_started].Last).OutputOn);
    }

    [Fact]
    public async Task EndedRun_ChangesNothingAfterwards_AndTheNextRunStartsFromNothing()
    {
        var first = Simulation.Start([_started]);
        first.Request(new ChannelTarget(_started, true, Simulation.Setpoints));
        await Until(() => first.GetPhase(_started) == ChannelPhase.Running);

        await first.DisposeAsync();
        var last = first[_started];
        Assert.Equal(ChannelPhase.Lost, first.GetPhase(_started));
        Assert.Throws<InvalidOperationException>(() => first.Request(new ChannelTarget(_started, false, NoSetpoints)));

        await using var second = Simulation.Start([_started]);
        await Until(() => second.GetPhase(_started) == ChannelPhase.Idle);
        Assert.Null(second[_started].Target);
        Assert.Same(last, first[_started]);
        await first.DisposeAsync();
    }

    [Fact]
    public async Task UnknownChannel_IsRefusedToTheCaller_AndTheRunContinues()
    {
        await using var runtime = Simulation.Start([_started]);
        Assert.Throws<KeyNotFoundException>(() => runtime.Request(new ChannelTarget(_untouched, true, Simulation.Setpoints)));
        await Until(() => runtime.GetPhase(_started) == ChannelPhase.Idle);
        await using var empty = Simulation.Start([]);
    }

    [Fact]
    public async Task TargetAfterTheBusStopped_IsMarkedAsNotDelivered_AndTheRunSurvives()
    {
        var driver = new DemoPsuDriver();
        var device = new DeviceDefinition(Guid.CreateVersion7(), "电源", Guid.CreateVersion7(), driver.Model, "1");
        var second = TimeSpan.FromSeconds(1);
        await using var runtime = new ChannelRuntime([_started],
            publish => new BusWorker(new ClosedPipe(), [device], [new(_started, device.Id, 1)], [driver], publish, second, second),
            staleAfter: second, settleWithin: second);
        await Until(() => runtime.GetPhase(_started) == ChannelPhase.Lost);

        for (var i = 0; i < 2; i++)
        {
            var before = runtime[_started].TargetAt;
            runtime.Request(new ChannelTarget(_started, true, Simulation.Setpoints));
            await Until(() => runtime[_started] is { Rejection: not null } state && state.TargetAt > before);
            Assert.Equal("总线未连接，目标未下发。", runtime[_started].Rejection!.Reason);
            Assert.Equal(ChannelPhase.Lost, runtime.GetPhase(_started));
        }
    }

    [Fact]
    public async Task UnboundChannelRequest_PublishesRejected_WithoutKillingOtherChannels_AndDisposeIsIdempotent()
    {
        var driver = new MemoryDriver();
        var device = new DeviceDefinition(Guid.CreateVersion7(), "电源", Guid.CreateVersion7(), driver.Model, "1");
        var second = TimeSpan.FromSeconds(2);
        // _untouched 在 channels 中但未绑定到 BusWorker，提交目标时不应拖垮 _started。
        var runtime = new ChannelRuntime([_started, _untouched],
            publish => new BusWorker(new IdlePipe(), [device], [new(_started, device.Id, 1)], [driver], publish, TimeSpan.FromMilliseconds(20), TimeSpan.Zero),
            staleAfter: second, settleWithin: second);
        await Until(() => runtime.GetPhase(_started) == ChannelPhase.Idle);

        runtime.Request(new ChannelTarget(_untouched, true, Simulation.Setpoints));
        await Until(() => runtime[_untouched].Rejection is not null);
        Assert.NotNull(runtime[_untouched].Rejection);
        Assert.Equal(ChannelPhase.Rejected, runtime.GetPhase(_untouched));

        // 消费线程仍存活，已绑定通道可正常开启。
        runtime.Request(new ChannelTarget(_started, true, Simulation.Setpoints));
        await Until(() => runtime.GetPhase(_started) == ChannelPhase.Running);

        await Task.WhenAll(runtime.DisposeAsync().AsTask(), runtime.DisposeAsync().AsTask());
        await runtime.DisposeAsync();
    }

    [Fact]
    public async Task RequestDuringSlowDispose_ThrowsImmediatelyWithoutMutatingTarget()
    {
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var driver = new SlowStopDriver(readStarted, releaseRead);
        var device = new DeviceDefinition(Guid.CreateVersion7(), "慢停电源", Guid.CreateVersion7(), driver.Model, "1");
        var second = TimeSpan.FromSeconds(5);

        var runtime = new ChannelRuntime([_started],
            publish => new BusWorker(new IdlePipe(), [device], [new(_started, device.Id, 1)], [driver], publish, TimeSpan.FromMilliseconds(10), TimeSpan.Zero),
            staleAfter: second, settleWithin: second);
        await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var disposing = runtime.DisposeAsync().AsTask();
        Assert.Throws<InvalidOperationException>(() => runtime.Request(new ChannelTarget(_started, true, Simulation.Setpoints)));
        Assert.Null(runtime[_started].Target);

        releaseRead.TrySetResult();
        await disposing.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class SlowStopDriver(TaskCompletionSource readStarted, TaskCompletionSource releaseRead) : IDeviceDriver, IDevice
    {
        public string Model => "slow-stop";
        public int LineCount => 1;
        public ValueTask<IDevice> AttachAsync(IBytePipe pipe, string address, CancellationToken cancellationToken) => new(this);
        public async ValueTask<IReadOnlyList<LineSample>> ReadAsync(CancellationToken cancellationToken)
        {
            readStarted.TrySetResult();
            await releaseRead.Task;
            return [new LineSample(1, false, new Dictionary<Quantity, double> { [Quantity.Voltage] = 0 })];
        }
        public ValueTask ApplyAsync(LineTarget target, CancellationToken cancellationToken) => default;
    }

    private sealed class IdlePipe : IBytePipe
    {
        public CancellationToken Closed => CancellationToken.None;
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) { await Task.Delay(Timeout.Infinite, cancellationToken); return 0; }
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => default;
        public ValueTask DisposeAsync() => default;
    }

    private sealed class MemoryDriver : IDeviceDriver, IDevice
    {
        private bool _on;
        public string Model => "mem-psu";
        public int LineCount => 1;
        public ValueTask<IDevice> AttachAsync(IBytePipe pipe, string address, CancellationToken cancellationToken) => new(this);
        public ValueTask<IReadOnlyList<LineSample>> ReadAsync(CancellationToken cancellationToken) =>
            new([new LineSample(1, _on, new Dictionary<Quantity, double> { [Quantity.Voltage] = _on ? 12 : 0 })]);
        public ValueTask ApplyAsync(LineTarget target, CancellationToken cancellationToken) { _on = target.OutputOn; return default; }
    }

    private sealed class ClosedPipe : IBytePipe
    {
        public CancellationToken Closed => new(canceled: true);
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) => throw new ObjectDisposedException(null);
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => throw new ObjectDisposedException(null);
        public ValueTask DisposeAsync() => default;
    }

    private double Read(ChannelRuntime runtime, Quantity quantity) =>
        runtime[_started].Last is ChannelSample sample ? sample.Values[quantity] : 0;

    private static async Task Until(Func<bool> reached)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!reached()) await Task.Delay(10, limit.Token);
    }
}
