using System.Collections.Concurrent;
using System.Diagnostics;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>调度规则。设备由内存替身实现，不经过网络。</summary>
public sealed class BusWorkerTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private readonly Guid _channel = Guid.CreateVersion7();
    private readonly Guid _other = Guid.CreateVersion7();
    private readonly BlockingCollection<ChannelReport> _reports = new(boundedCapacity: 8);

    private static IReadOnlyDictionary<Quantity, double> Volts(double value) => new Dictionary<Quantity, double> { [Quantity.Voltage] = value };
    private static DeviceDefinition Device(string name, string model) => new(Guid.CreateVersion7(), name, Guid.CreateVersion7(), model, "");

    [Fact]
    public async Task TargetArrivingDuringAnExchange_IsNeitherProvenNorRejectedByIt()
    {
        var state = new ChannelState(_channel);
        var phases = new List<ChannelPhase>();
        var done = new TaskCompletionSource();
        var reads = 0;
        BusWorker worker = null!;

        void Request(double volts)
        {
            Thread.Sleep(1);
            var target = new ChannelTarget(_channel, true, Volts(volts));
            state = state.Request(target, SteadyClock.UtcNow);
            worker.Submit(target);
        }

        var stub = new StubDevice
        {
            // 输出原本就开着，读到一半才收到第一个目标。
            Read = () =>
            {
                if (++reads == 1) Request(1);
                return [new LineSample(1, true, Volts(0))];
            },
            // 设备答复第一个目标之前，第二个目标已经取代它。
            Apply = target =>
            {
                if (target.Setpoints[Quantity.Voltage] != 1) return;
                Request(2);
                throw new DeviceRejectedException("拒绝");
            }
        };
        var device = Device("设备", stub.Model);
        worker = Create([device], [new(_channel, device.Id, 1)], [stub], report =>
        {
            state = state.Apply(report);
            phases.Add(state.GetPhase(SteadyClock.UtcNow, Limit, Limit));
            if (phases.Count == 3) done.SetResult();
        });
        await RunAsync(worker, () => Assert.True(done.Task.Wait(Limit)));
        Assert.Equal([ChannelPhase.Pending, ChannelPhase.Pending, ChannelPhase.Running], phases.Take(3));
    }

    [Fact]
    public async Task MissingOrInvalidReadings_AreLost_InsteadOfReachingTheKernel()
    {
        var stub = new StubDevice { Read = () => [new LineSample(1, true, Volts(double.NaN))] };
        var device = Device("设备", stub.Model);
        var worker = Create([device], [new(_channel, device.Id, 1), new(_other, device.Id, 2)], [stub]);
        await RunAsync(worker, () =>
        {
            var reasons = new[] { Next<ChannelReport>(), Next<ChannelReport>() }.ToDictionary(r => r.ChannelId, r => Assert.IsType<ChannelLost>(r).Reason);
            Assert.Equal("设备返回了无效数值。", reasons[_channel]);
            Assert.Equal("设备未返回该路数据。", reasons[_other]);
        });
    }

    [Fact]
    public async Task FailingDevice_IsLoggedOncePerChange_WithTheOriginalException()
    {
        var name = $"设备{Guid.CreateVersion7():N}";
        var failing = true;
        var stub = new StubDevice { Read = () => Volatile.Read(ref failing) ? throw new NotSupportedException("驱动缺陷") : [new LineSample(1, true, Volts(5))] };
        var device = Device(name, stub.Model);
        using var log = new Log(name);
        var worker = Create([device], [new(_channel, device.Id, 1)], [stub]);
        await RunAsync(worker, () =>
        {
            for (var i = 0; i < 5; i++) Assert.Equal("驱动缺陷", Next<ChannelLost>().Reason);
            Volatile.Write(ref failing, false);
            for (var i = 0; i < 5; i++) Next<ChannelSample>();
        });
        Assert.Equal([TraceEventType.Warning, TraceEventType.Information], log.Entries.Select(entry => entry.Type));
        Assert.Contains(nameof(NotSupportedException), log.Entries.First().Message);
    }

    [Fact]
    public async Task EndlessNoise_EndsTheWorker_InsteadOfReadingOutOfStep()
    {
        var stub = new StubDevice { Read = () => throw new TimeoutException("设备未应答。") };
        var device = Device("设备", stub.Model);
        using var log = new Log("无法重新同步");
        var worker = new BusWorker(new StubPipe(noisy: true), [device], [new(_channel, device.Id, 1)], [stub],
            _reports.Add, interval: TimeSpan.FromMilliseconds(5), quiet: TimeSpan.FromMilliseconds(500),
            recoveryLimit: TimeSpan.FromMilliseconds(80));
        await worker.RunAsync(CancellationToken.None).WaitAsync(Limit);
        Assert.Equal(["设备未应答。", "总线持续有数据，无法重新同步。"], _reports.Select(report => Assert.IsType<ChannelLost>(report).Reason));
        Assert.Equal(TraceEventType.Error, Assert.Single(log.Entries).Type);
        Assert.Throws<InvalidOperationException>(() => worker.Submit(new ChannelTarget(_channel, false, Volts(0))));
    }

    [Fact]
    public async Task UnboundDevice_IsNeverTouched_AndDriversNeverRunOnTheCallersContext()
    {
        var bound = new StubDevice("bound") { Read = () => [new LineSample(1, null, Volts(5))] };
        var unbound = new StubDevice("unbound");
        var device = Device("已绑定", bound.Model);
        var worker = Create([Device("未绑定", unbound.Model), device], [new(_channel, device.Id, 1)], [bound, unbound]);
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        await RunAsync(worker, () => { for (var i = 0; i < 5; i++) Next<ChannelSample>(); });
        Assert.Equal((1, 0), (bound.Attached, unbound.Attached));
        Assert.Null(bound.Context);
    }

    [Fact]
    public void UnknownModelOrLine_IsRefusedBeforeAnythingRuns()
    {
        var stub = new StubDevice();
        var device = Device("电源", stub.Model);
        Assert.Contains("没有对应的驱动", Assert.Throws<InvalidOperationException>(() => Create([Device("电源", "未知型号")], [], [stub])).Message);
        Assert.Contains("没有第 3 路", Assert.Throws<InvalidOperationException>(() => Create([device], [new(_channel, device.Id, 3)], [stub])).Message);
        Assert.Throws<KeyNotFoundException>(() => Create([device], [], [stub]).Submit(new ChannelTarget(_channel, false, Volts(0))));
    }

    [Fact]
    public async Task ContinuousTargets_DoNotStarveReadAsync_AndDuplicateLineIsIsolated()
    {
        // 1. Apply 持续不断重新提交目标时，有界上限保证 ReadAsync 依然被执行。
        var readCount = 0;
        var stub1 = new StubDevice("starve");
        var dev1 = Device("电源1", stub1.Model);
        BusWorker? worker1 = null;
        stub1.Apply = _ => worker1?.Submit(new ChannelTarget(_channel, true, Volts(12)));
        stub1.Read = () => { Interlocked.Increment(ref readCount); return [new LineSample(1, true, Volts(12))]; };
        worker1 = Create([dev1], [new(_channel, dev1.Id, 1)], [stub1]);
        worker1.Submit(new ChannelTarget(_channel, true, Volts(12)));
        await RunAsync(worker1, () => Assert.IsType<ChannelSample>(Next<ChannelSample>()));
        Assert.True(Volatile.Read(ref readCount) >= 1);

        // 2. 驱动返回重复 Line=1 样本时，仅隔离第 1 路报失联，第 2 路保持正常且不重置连接。
        var ch2 = Guid.CreateVersion7();
        var stub2 = new StubDevice("dup-line")
        {
            Read = () =>
            [
                new LineSample(1, true, Volts(12)),
                new LineSample(1, true, Volts(12)),
                new LineSample(2, true, Volts(5))
            ]
        };
        var dev2 = Device("电源2", stub2.Model);
        var reports = new ConcurrentQueue<ChannelReport>();
        var worker2 = Create([dev2], [new(_channel, dev2.Id, 1), new(ch2, dev2.Id, 2)], [stub2], publish: reports.Enqueue);
        await RunAsync(worker2, () =>
        {
            using var limit = new CancellationTokenSource(Limit);
            while (!reports.Any(r => r.ChannelId == _channel && r is ChannelLost) ||
                   !reports.Any(r => r.ChannelId == ch2 && r is ChannelSample))
                Thread.Yield();
        });
        Assert.Equal(1, stub2.Attached);
        Assert.Contains(reports, r => r is ChannelLost lost && lost.ChannelId == _channel && lost.Reason.Contains("重复路号"));
        Assert.Contains(reports, r => r is ChannelSample sample && sample.ChannelId == ch2 && sample.Values[Quantity.Voltage] == 5);
    }

    private BusWorker Create(DeviceDefinition[] devices, ChannelBinding[] bindings, IDeviceDriver[] drivers,
        Action<ChannelReport>? publish = null, bool noisy = false) =>
        new(new StubPipe(noisy), devices, bindings, drivers, publish ?? _reports.Add,
            interval: TimeSpan.FromMilliseconds(1), quiet: TimeSpan.FromMilliseconds(noisy ? 200 : 1));

    private T Next<T>() where T : ChannelReport
    {
        while (_reports.TryTake(out var report, Limit)) if (report is T match) return match;
        throw new TimeoutException($"没有等到 {typeof(T).Name}。");
    }

    private async Task RunAsync(BusWorker worker, Action check)
    {
        using var stop = new CancellationTokenSource();
        var running = worker.RunAsync(stop.Token);
        try { check(); }
        finally
        {
            stop.Cancel();
            while (!running.IsCompleted) _reports.TryTake(out _, 5);
            await running;
        }
    }

    private sealed class StubDevice(string model = "stub") : IDeviceDriver, IDevice
    {
        public Func<IReadOnlyList<LineSample>> Read = () => [];
        public Action<LineTarget> Apply = _ => { };
        public SynchronizationContext? Context;
        public int Attached;
        public string Model => model;
        public int LineCount => 2;

        public ValueTask<IDevice> AttachAsync(IBytePipe pipe, string address, CancellationToken cancellationToken)
        {
            (Attached, Context) = (Attached + 1, SynchronizationContext.Current);
            return new(this);
        }

        public ValueTask<IReadOnlyList<LineSample>> ReadAsync(CancellationToken cancellationToken) => new(Read());

        public ValueTask ApplyAsync(LineTarget target, CancellationToken cancellationToken)
        {
            Apply(target);
            return default;
        }
    }

    private sealed class StubPipe(bool noisy) : IBytePipe
    {
        public CancellationToken Closed => CancellationToken.None;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            await Task.Delay(noisy ? 5 : Timeout.Infinite, cancellationToken);
            return 1;
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => default;
        public ValueTask DisposeAsync() => default;
    }

    /// <summary>只收集含有指定文字的诊断，不受并行测试影响。</summary>
    private sealed class Log : TraceListener
    {
        private readonly string _text;
        public readonly ConcurrentQueue<(TraceEventType Type, string Message)> Entries = new();

        public Log(string text)
        {
            _text = text;
            Trace.Listeners.Add(this);
        }

        public override bool IsThreadSafe => true;
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
        {
            if (message?.Contains(_text) == true) Entries.Enqueue((eventType, message));
        }

        protected override void Dispose(bool disposing)
        {
            Trace.Listeners.Remove(this);
            base.Dispose(disposing);
        }
    }
}
