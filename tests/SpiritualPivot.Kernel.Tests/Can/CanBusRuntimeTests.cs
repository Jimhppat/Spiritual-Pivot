using System.Collections.Concurrent;
using System.Threading.Channels;
using SpiritualPivot.Application.Can;
using SpiritualPivot.Kernel.Can;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Can;

/// <summary>CAN 总线运行时收发并发、过期失效、全链路超时与停机通知测试。</summary>
public sealed class CanBusRuntimeTests
{
    private static readonly CanMessageSpec TelemetrySpec = new("Telemetry", 0x200, 8,
    [
        new CanSignalSpec("Voltage", 0, 32, valueType: CanSignalValueType.Float32, unit: "V")
    ]);

    private static readonly CanMessageSpec CmdSpec = new("Command", 0x100, 8,
    [
        new CanSignalSpec("SetV", 0, 16, scale: 0.1, unit: "V")
    ]);

    private static readonly CanProtocol Protocol = new("TestProto", [TelemetrySpec, CmdSpec]);

    [Fact]
    public async Task SerializedTx_EncodedSend_AndNonFatalTxErrorIsolation()
    {
        var bus = new MemoryCanBus();
        var concurrentSends = 0;
        var maxConcurrent = 0;
        var failOnce = 0;

        bus.OnSend = async (_, ct) =>
        {
            var active = Interlocked.Increment(ref concurrentSends);
            maxConcurrent = Math.Max(maxConcurrent, active);
            try
            {
                await Task.Yield();
                if (Interlocked.Exchange(ref failOnce, 1) == 0) throw new IOException("瞬时发送失败");
            }
            finally { Interlocked.Decrement(ref concurrentSends); }
        };

        await using var runtime = new CanBusRuntime(bus, Protocol);
        await Assert.ThrowsAsync<IOException>(() => runtime.SendAsync("Command", new Dictionary<string, double> { ["SetV"] = 12.0 }));

        // 瞬时发送失败后，后续并发发送仍串行成功。
        await Task.WhenAll(Enumerable.Range(1, 20).Select(i =>
            runtime.SendAsync("Command", new Dictionary<string, double> { ["SetV"] = i })));

        Assert.Equal(1, maxConcurrent);
        Assert.Equal(20, bus.SentFrames.Count);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => runtime.SendAsync("Missing", new Dictionary<string, double>()));
    }

    [Fact]
    public async Task RxDecode_MaxAgeFreshness_NonFiniteProtection_AndCallbackIsolation()
    {
        var clock = new FakeTimeProvider();
        var bus = new MemoryCanBus();
        var msgReceived = new TaskCompletionSource<CanDecodedMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var unknownReceived = new TaskCompletionSource<CanFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        var threwMsg = 0;
        var threwUnknown = 0;

        var runtime = new CanBusRuntime(bus, Protocol,
            onMessage: msg =>
            {
                if (Interlocked.Exchange(ref threwMsg, 1) == 0) throw new InvalidOperationException("订阅方异常");
                msgReceived.TrySetResult(msg);
            },
            onUnknownFrame: frame =>
            {
                if (Interlocked.Exchange(ref threwUnknown, 1) == 0) throw new InvalidOperationException("未知帧异常");
                unknownReceived.TrySetResult(frame);
            },
            timeProvider: clock);

        // 先发一条有效浮点帧（触发一次回调异常后仍存活），再发第二条验证接收。
        bus.PushRx(CanSignalCodec.Encode(TelemetrySpec, new Dictionary<string, double> { ["Voltage"] = 12.5 }));
        bus.PushRx(CanSignalCodec.Encode(TelemetrySpec, new Dictionary<string, double> { ["Voltage"] = 24.0 }));
        var latestMsg = await msgReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(24.0, latestMsg.Signals["Voltage"].Value, precision: 5);
        Assert.True(runtime.TryGetLatest("Telemetry", TimeSpan.FromSeconds(5), out var snap));
        Assert.Equal(24.0, snap.Signals["Voltage"].Value, precision: 5);

        // 发送非有限浮点（NaN）不应覆盖既有合法快照；推进时间超过 maxAge 后快照过期。
        var nanPayload = new byte[8];
        BitConverter.TryWriteBytes(nanPayload.AsSpan(0, 4), float.NaN);
        bus.PushRx(new CanFrame(0x200, nanPayload));
        bus.PushRx(new CanFrame(0x700, [1, 2]));
        bus.PushRx(new CanFrame(0x701, [3, 4]));
        Assert.Equal(0x701u, (await unknownReceived.Task.WaitAsync(TimeSpan.FromSeconds(5))).ArbitrationId);

        Assert.True(runtime.TryGetLatest(0x200, isExtended: false, TimeSpan.FromSeconds(5), out var stillValid));
        Assert.Equal(24.0, stillValid.Signals["Voltage"].Value, precision: 5);

        clock.Advance(TimeSpan.FromSeconds(6));
        Assert.False(runtime.TryGetLatest("Telemetry", TimeSpan.FromSeconds(5), out _));

        // 释放后即使 maxAge 很大也返回 false，且不释放调用方持有的 bus。
        await runtime.DisposeAsync();
        Assert.False(runtime.TryGetLatest("Telemetry", TimeSpan.FromHours(1), out _));
        Assert.False(bus.IsDisposed);
    }

    [Fact]
    public async Task RequestAsync_HandlesFastResponseRace_StalledSendTimeout_RxTimeout_AndPredicateFault()
    {
        var clock = new FakeTimeProvider();
        var bus = new MemoryCanBus();
        await using var runtime = new CanBusRuntime(bus, Protocol, timeProvider: clock);

        // 1. 极速应答竞态：SendAsync 返回前应答帧已到达，不丢帧。
        bus.OnSend = (frame, _) =>
        {
            bus.PushRx(new CanFrame(0x101, [0xAA, 0x55]));
            return ValueTask.CompletedTask;
        };
        var fastResp = await runtime.RequestAsync(new CanFrame(0x100, [1]), f => f.ArbitrationId == 0x101, TimeSpan.FromSeconds(2));
        Assert.Equal((byte)0xAA, fastResp.Payload.Span[0]);

        // 2. 适配器发送卡死（永远不完成除非被取消）：超时覆盖发送阶段并抛 TimeoutException。
        var sendStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bus.OnSend = async (_, ct) =>
        {
            sendStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var stalledReq = runtime.RequestAsync(new CanFrame(0x100, [2]), f => f.ArbitrationId == 0x101, TimeSpan.FromSeconds(1));
        await sendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<TimeoutException>(() => stalledReq.WaitAsync(TimeSpan.FromSeconds(5)));

        // 3. 发送成功但无应答：推进虚拟时钟触发 TimeoutException。
        bus.OnSend = null;
        var rxTimeoutReq = runtime.RequestAsync(new CanFrame(0x100, [3]), f => f.ArbitrationId == 0x102, TimeSpan.FromSeconds(1));
        await Until(() => bus.SentFrames.Any(f => f.Payload.Span[0] == 3));
        clock.Advance(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<TimeoutException>(() => rxTimeoutReq.WaitAsync(TimeSpan.FromSeconds(5)));

        // 4. 匹配谓词抛异常只失败该调用者，不拖垮 RX 循环。
        var badPredReq = runtime.RequestAsync(new CanFrame(0x100, [4]), _ => throw new InvalidOperationException("谓词坏了"), TimeSpan.FromSeconds(5));
        await Until(() => bus.SentFrames.Any(f => f.Payload.Span[0] == 4));
        bus.PushRx(new CanFrame(0x103, [9]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => badPredReq.WaitAsync(TimeSpan.FromSeconds(5)));

        // 后续正常请求依然成功。
        var okReq = runtime.RequestAsync(new CanFrame(0x100, [5]), f => f.ArbitrationId == 0x104, TimeSpan.FromSeconds(5));
        await Until(() => bus.SentFrames.Any(f => f.Payload.Span[0] == 5));
        bus.PushRx(new CanFrame(0x104, [7]));
        Assert.Equal((byte)7, (await okReq.WaitAsync(TimeSpan.FromSeconds(5))).Payload.Span[0]);
    }

    [Fact]
    public async Task RxTerminalFailure_StopsWholeRuntimeCompletesTask_AndConcurrentDisposeIsIdempotent()
    {
        var bus = new MemoryCanBus();
        var runtime = new CanBusRuntime(bus, Protocol);
        var pending = runtime.RequestAsync(new CanFrame(0x100, [1]), f => f.ArbitrationId == 0x199, TimeSpan.FromSeconds(30));
        await Until(() => bus.SentFrames.Count == 1);

        // 模拟 RX 致命故障（bus.Closed 未触发）：必须联动停止 TX、报错挂起请求并完成 Completion。
        bus.FailRx(new IOException("CAN 适配器断开"));
        await runtime.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.SendAsync(new CanFrame(0x100, [2])));

        await Task.WhenAll(runtime.DisposeAsync().AsTask(), runtime.DisposeAsync().AsTask());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => runtime.SendAsync(new CanFrame(0x100, [3])));
        Assert.False(bus.IsDisposed);
    }

    [Fact]
    public async Task DisposedBusClosedToken_AndTxFatalExit_TerminateSymmetricallyWithoutFaultingCompletion()
    {
        // 1. bus.Closed 直接抛 ObjectDisposedException：Completion 正常完结，不产生未处理故障。
        var disposedBus = new DisposedClosedTokenBus();
        await using (var runtime = new CanBusRuntime(disposedBus, Protocol))
        {
            await runtime.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.SendAsync(new CanFrame(0x100, [1])));
        }

        // 2. TX 致命退出（模拟底层关闭）：RX 联动退出，Completion 完结，TryGetLatest 返回 false。
        var bus = new MemoryCanBus();
        await using var txStopRuntime = new CanBusRuntime(bus, Protocol);
        bus.PushRx(CanSignalCodec.Encode(TelemetrySpec, new Dictionary<string, double> { ["Voltage"] = 12.0 }));
        await Until(() => txStopRuntime.TryGetLatest("Telemetry", TimeSpan.FromSeconds(5), out _));

        bus.SignalClosed();
        await txStopRuntime.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(txStopRuntime.TryGetLatest("Telemetry", TimeSpan.FromSeconds(5), out _));
    }

    [Fact]
    public async Task ConcurrentWaiters_TimedOutFirstWaiterDoesNotSwallowFrameForSecondWaiter()
    {
        var clock = new FakeTimeProvider();
        var bus = new MemoryCanBus();
        await using var runtime = new CanBusRuntime(bus, Protocol, timeProvider: clock);

        var pred1Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePred1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var req1 = runtime.RequestAsync(new CanFrame(0x100, [1]), f =>
        {
            if (f.ArbitrationId != 0x150) return false;
            pred1Entered.TrySetResult();
            releasePred1.Task.GetAwaiter().GetResult();
            return true;
        }, TimeSpan.FromSeconds(1));
        var req2 = runtime.RequestAsync(new CanFrame(0x100, [2]), f => f.ArbitrationId == 0x150, TimeSpan.FromSeconds(10));
        await Until(() => bus.SentFrames.Count == 2);

        // 推入应答帧，让 req1 谓词阻塞在其上，期间推进时钟使 req1 超时，再放行谓词 -> req2 必须拿到帧。
        bus.PushRx(new CanFrame(0x150, [0x42]));
        await pred1Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<TimeoutException>(() => req1.WaitAsync(TimeSpan.FromSeconds(5)));
        releasePred1.TrySetResult();

        var received = await req2.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((byte)0x42, received.Payload.Span[0]);
    }

    private sealed class DisposedClosedTokenBus : ICanBus
    {
        private readonly CancellationTokenSource _cts = new();
        public DisposedClosedTokenBus() => _cts.Dispose();
        public CancellationToken Closed => _cts.Token;
        public ValueTask SendAsync(CanFrame frame, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask<CanFrame> ReceiveAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromException<CanFrame>(new ObjectDisposedException(nameof(DisposedClosedTokenBus)));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class MemoryCanBus : ICanBus
    {
        private readonly Channel<CanFrame> _rx = Channel.CreateUnbounded<CanFrame>();
        private readonly CancellationTokenSource _closed = new();
        private readonly ConcurrentQueue<CanFrame> _sent = new();

        public Func<CanFrame, CancellationToken, ValueTask>? OnSend { get; set; }
        public IReadOnlyCollection<CanFrame> SentFrames => _sent;
        public bool IsDisposed { get; private set; }
        public CancellationToken Closed => _closed.Token;

        public void PushRx(CanFrame frame) => _rx.Writer.TryWrite(frame);
        public void FailRx(Exception ex) => _rx.Writer.TryComplete(ex);
        public void SignalClosed() => _closed.Cancel();

        public async ValueTask SendAsync(CanFrame frame, CancellationToken cancellationToken = default)
        {
            if (OnSend is { } hook) await hook(frame, cancellationToken);
            _sent.Enqueue(frame);
        }

        public ValueTask<CanFrame> ReceiveAsync(CancellationToken cancellationToken = default) =>
            _rx.Reader.ReadAsync(cancellationToken);

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;
            _closed.Cancel();
            _rx.Writer.TryComplete();
            _closed.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private readonly Lock _gate = new();
        private readonly List<FakeTimer> _timers = [];
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Volatile.Read(ref _ticks);

        public void Advance(TimeSpan delta)
        {
            List<FakeTimer> due = [];
            lock (_gate)
            {
                _ticks += delta.Ticks;
                foreach (var timer in _timers)
                {
                    if (timer.IsDue(_ticks)) due.Add(timer);
                }
            }
            foreach (var timer in due) timer.Fire();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(this, callback, state);
            timer.Change(dueTime, period);
            lock (_gate) _timers.Add(timer);
            return timer;
        }

        private void Remove(FakeTimer timer) { lock (_gate) _timers.Remove(timer); }

        private sealed class FakeTimer(FakeTimeProvider owner, TimerCallback callback, object? state) : ITimer
        {
            private long _dueAt = long.MaxValue;
            private bool _disposed;

            public bool IsDue(long now)
            {
                if (_disposed || now < _dueAt) return false;
                _dueAt = long.MaxValue;
                return true;
            }

            public void Fire() { if (!_disposed) callback(state); }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (owner._gate)
                {
                    if (_disposed) return false;
                    _dueAt = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : owner._ticks + dueTime.Ticks;
                    return true;
                }
            }

            public void Dispose() { _disposed = true; owner.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private static async Task Until(Func<bool> reached)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!reached()) await Task.Delay(5, limit.Token);
    }
}
