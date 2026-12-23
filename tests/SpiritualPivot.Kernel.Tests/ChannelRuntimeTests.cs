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
    [InlineData(61d, null)]
    [InlineData(12d, 1d)]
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
