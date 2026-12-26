using System.Diagnostics;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Application.Devices;

/// <summary>向模块发一次只读请求，收到应答即返回。</summary>
public delegate Task DevicePing(IBytePipe pipe, DeviceDefinition device, CancellationToken cancellationToken);

/// <summary>占用已打开的总线，定时测量模块应答延迟。</summary>
internal sealed class BusLatencyMonitor(
    IConnectionManager manager, DevicePing ping, TimeSpan interval, Action changed, IBlackBoxRecorder? blackBox = null)
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan RecoveryLimit = TimeSpan.FromSeconds(2);

    private sealed class Session(IBytePipe pipe)
    {
        public readonly IBytePipe Pipe = pipe;
        public readonly SemaphoreSlim Turn = new(1, 1);
        public readonly HashSet<Guid> Failing = [];
        public readonly HashSet<Guid> Answered = [];
        public bool Dirty;
        public Task Loop = Task.CompletedTask;
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Session> _sessions = [];
    private readonly HashSet<Session> _activeLoops = [];
    private readonly Dictionary<Guid, BusLatency> _latest = [];
    private readonly HashSet<Guid> _suspended = [];
    private ILookup<Guid, DeviceDefinition> _devices = Array.Empty<DeviceDefinition>().ToLookup(device => device.BusId);

    /// <summary>最近一轮结果；尚未测完时为 null。</summary>
    public BusLatency? Get(Guid busId)
    {
        lock (_gate) return _latest.GetValueOrDefault(busId);
    }

    /// <summary>总线是否只被延迟监测占用。</summary>
    public bool Holds(Guid busId)
    {
        lock (_gate) return _sessions.TryGetValue(busId, out var session) && !session.Pipe.Closed.IsCancellationRequested;
    }

    public void SetDevices(IEnumerable<DeviceDefinition> devices)
    {
        var next = devices.ToLookup(device => device.BusId);
        lock (_gate) _devices = next;
    }

    /// <summary>总线已打开且空闲时开始监测。</summary>
    public void TryStart(Guid busId)
    {
        lock (_gate)
        {
            if (_suspended.Contains(busId)) return;
            if (manager.GetSnapshot(busId) is not { State: BusState.Connected, IsAcquired: false }) return;
            IBytePipe pipe;
            try { pipe = manager.Acquire(busId); }
            catch (InvalidOperationException ex)
            {
                Trace.TraceWarning("[SpiritualPivot] 延迟监测未能占用总线：{0}", ex.Message);
                return;
            }

            var session = _sessions[busId] = new Session(pipe);
            _latest.Remove(busId);
            if (!_devices.Contains(busId)) _latest[busId] = new BusLatency(null, 0, 0);
            session.Loop = Task.Run(() => PollAsync(busId, session));
            _activeLoops.Add(session);
        }
    }

    /// <summary>与监测轮流使用总线；未监测时传入 null。</summary>
    public async Task<T> RunExclusiveAsync<T>(Guid busId, Func<IBytePipe?, Task<T>> action, CancellationToken cancellationToken)
    {
        Session? session;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(busId, out session) || session.Pipe.Closed.IsCancellationRequested)
            {
                session = null;
                if (!_suspended.Add(busId)) throw new InvalidOperationException("总线已有读写会话。");
            }
        }

        if (session is null)
        {
            try { return await action(null).ConfigureAwait(false); }
            finally
            {
                lock (_gate) _suspended.Remove(busId);
                TryStart(busId);
            }
        }

        await session.Turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(session.Pipe.Closed.IsCancellationRequested, session.Pipe);
            if (session.Dirty)
            {
                await BusSilence.WaitAsync(session.Pipe, Quiet, RecoveryLimit, TimeProvider.System, cancellationToken).ConfigureAwait(false);
                session.Dirty = false;
            }
            return await action(session.Pipe).ConfigureAwait(false);
        }
        finally
        {
            session.Dirty = true;
            session.Turn.Release();
        }
    }

    /// <summary>连接全部释放后，等待监测循环退出。</summary>
    public Task WaitForExitAsync()
    {
        lock (_gate) return Task.WhenAll(_activeLoops.Select(session => session.Loop).ToArray());
    }

    private async Task PollAsync(Guid busId, Session session)
    {
        var closed = session.Pipe.Closed;
        try
        {
            while (true)
            {
                DeviceDefinition[] devices;
                lock (_gate) devices = [.. _devices[busId]];
                TimeSpan? slowest = null;
                var responded = 0;
                if (devices.Length == 0) await UseAsync(session, null, closed).ConfigureAwait(false);
                foreach (var device in devices)
                {
                    if (await UseAsync(session, device, closed).ConfigureAwait(false) is not { } elapsed) continue;
                    responded++;
                    if (slowest is null || elapsed > slowest) slowest = elapsed;
                }

                var isCurrent = false;
                lock (_gate)
                {
                    if (_sessions.GetValueOrDefault(busId) == session)
                    {
                        _latest[busId] = new BusLatency(
                            slowest, responded, devices.Length, devices.Any(device => session.Answered.Contains(device.Id)));
                        isCurrent = true;
                    }
                }
                if (isCurrent) changed();
                await Task.Delay(interval, closed).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException || (ex is OperationCanceledException && closed.IsCancellationRequested))
        {
            // 连接已关闭，断开原因由连接日志记录。
        }
        catch (Exception ex)
        {
            Trace.TraceError("[SpiritualPivot] 延迟监测已停止：{0}", ex);
            blackBox?.Record(BlackBoxCategory.Bus, BlackBoxSeverity.Fault, "Bus.LatencyMonitorStopped",
                $"总线延迟监测异常停止：{ex.Message}", busId);
        }
        finally
        {
            lock (_gate)
            {
                _activeLoops.Remove(session);
                if (_sessions.GetValueOrDefault(busId) == session)
                {
                    _sessions.Remove(busId);
                    _latest.Remove(busId);
                }
            }
            if (!session.Pipe.Closed.IsCancellationRequested)
            {
                try { await session.Pipe.DisposeAsync().ConfigureAwait(false); }
                catch (Exception ex) { Trace.TraceWarning("[SpiritualPivot] 延迟监测释放总线失败：{0}", ex.Message); }
            }
        }
    }

    // 没有模块时只收不发，用来发现对端断开或转换器拔出。
    private async Task<TimeSpan?> UseAsync(Session session, DeviceDefinition? device, CancellationToken closed)
    {
        await session.Turn.WaitAsync(closed).ConfigureAwait(false);
        try
        {
            if (session.Dirty || device is null)
                await BusSilence.WaitAsync(session.Pipe, Quiet, RecoveryLimit, TimeProvider.System, closed).ConfigureAwait(false);
            session.Dirty = false;
            if (device is null) return null;
            var started = Stopwatch.GetTimestamp();
            await ping(session.Pipe, device, closed).ConfigureAwait(false);
            var elapsed = Stopwatch.GetElapsedTime(started);
            session.Answered.Add(device.Id);
            if (session.Failing.Remove(device.Id))
            {
                Trace.TraceInformation("[SpiritualPivot] 模块“{0}”已恢复应答。", device.Name);
                blackBox?.Record(BlackBoxCategory.Bus, BlackBoxSeverity.Info, "Device.PingRecovered",
                    $"模块“{device.Name}”已恢复应答（{Math.Max(1, elapsed.TotalMilliseconds):F0} ms）", device.Id, device.Name);
            }
            return elapsed;
        }
        catch (Exception ex) when (ex is not ObjectDisposedException && (ex is not OperationCanceledException || !closed.IsCancellationRequested))
        {
            // 迟到应答会混入下一次测量，先标记待清空。
            session.Dirty = true;
            if (device is not null && session.Failing.Add(device.Id))
            {
                Trace.TraceWarning("[SpiritualPivot] 模块“{0}”没有正常应答：{1}", device.Name, ex.Message);
                blackBox?.Record(BlackBoxCategory.Bus, BlackBoxSeverity.Warning, "Device.PingFailed",
                    $"模块“{device.Name}”无应答：{ex.Message}", device.Id, device.Name);
            }
            return null;
        }
        finally { session.Turn.Release(); }
    }
}
