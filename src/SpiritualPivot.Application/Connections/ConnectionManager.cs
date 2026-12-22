using System.Diagnostics;
using SpiritualPivot.Kernel.Connections;

namespace SpiritualPivot.Application.Connections;

/// <summary>一个实例管理一个项目。锁只保护目录和状态切换，任何外部 I/O 都在锁外运行。</summary>
public sealed partial class ConnectionManager : IConnectionManager
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);
    private readonly ITransportFactory _factory;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly Queue<BusSnapshot> _notifications = [];
    private bool _publishing;
    private Task _publisher = Task.CompletedTask;
    private bool _disposed;
    private Task? _shutdown;
    private long _generation;

    public ConnectionManager(ITransportFactory factory, IEnumerable<BusDefinition> definitions)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        ApplyDefinitions(definitions);
    }

    public event Action<BusSnapshot>? StateChanged;

    private sealed class Entry(BusDefinition definition)
    {
        public BusDefinition Definition = definition;
        public Session? Active;
        public BusSnapshot Snapshot = new(definition.Id, BusState.Disconnected, false, 0, null, null, false);
    }

    private sealed class Session(BusDefinition definition)
    {
        public BusDefinition Definition { get; } = definition;
        public readonly CancellationTokenSource Lifetime = new();
        public readonly SemaphoreSlim Writer = new(1, 1);
        public readonly TaskCompletionSource Drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<TransportOpenResult> Opening = null!;
        public Task<ConnectionResult> Ready = null!;
        public IBytePipe Pipe => Opening.Result.Pipe!;
        public Task? Closing;
        public int InFlight;
        public bool Reading;
    }

    /// <summary>仅同步已提交的配置。改名保留现有会话，其他在线变更整批拒绝。</summary>
    public void ApplyDefinitions(IEnumerable<BusDefinition> definitions)
    {
        var buses = definitions.ToArray();
        BusDefinition.Validate(buses);
        var next = buses.ToDictionary(bus => bus.Id);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            foreach (var entry in _entries.Values)
                if (entry.Active is not null && (!next.TryGetValue(entry.Definition.Id, out var bus) ||
                    !entry.Definition.HasSameConnection(bus)))
                    throw new InvalidOperationException($"请先断开总线“{entry.Definition.Name}”。");

            foreach (var removed in _entries.Keys.Except(next.Keys).ToArray()) _entries.Remove(removed);
            foreach (var bus in buses)
            {
                if (_entries.TryGetValue(bus.Id, out var entry) && entry.Definition.HasSameConnection(bus))
                    entry.Definition = bus;
                else
                    _entries[bus.Id] = new Entry(bus);
            }
        }
    }

    private Entry Find(Guid id) => _entries.TryGetValue(id, out var entry) ? entry :
        throw new KeyNotFoundException($"未找到已保存的总线：{id:D}。");

    public BusSnapshot GetSnapshot(Guid busId)
    {
        lock (_gate) return Find(busId).Snapshot;
    }

    public async Task ConnectAsync(Guid busId, CancellationToken cancellationToken = default)
    {
        var result = await TryConnectAsync(busId, cancellationToken).ConfigureAwait(false);
        result.Failure?.Throw();
    }

    public Task<ConnectionResult> TryConnectAsync(Guid busId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var entry = Find(busId);
            if (entry.Active is { } current)
            {
                if (current.Closing is not null) throw new InvalidOperationException("上一次连接尚未释放。");
                return current.Ready.WaitAsync(cancellationToken);
            }

            var session = entry.Active = new Session(entry.Definition);
            var opening = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Lifetime.Token);
            opening.CancelAfter(entry.Definition.Timeouts.OpenMs);
            session.Opening = Task.Run(async () =>
            {
                opening.Token.ThrowIfCancellationRequested();
                return await _factory.TryOpenAsync(session.Definition.Endpoint, opening.Token).ConfigureAwait(false);
            });
            SetState(entry, new(busId, BusState.Connecting, false, ++_generation, null, null, false));
            session.Ready = Task.Run(() => CompleteOpenAsync(entry, session, opening, cancellationToken));
            return session.Ready;
        }
    }

    private async Task<ConnectionResult> CompleteOpenAsync(Entry entry, Session session, CancellationTokenSource opening, CancellationToken caller)
    {
        var token = opening.Token;
        try
        {
            ConnectionFailure? failure;
            try
            {
                failure = (await session.Opening.WaitAsync(token).ConfigureAwait(false)).Failure;
            }
            catch (Exception ex)
            {
                failure = ConnectionFailure.FromOpen(session.Definition.Endpoint, ex);
            }

            bool canceled;
            Task cleanup;
            lock (_gate)
            {
                canceled = caller.IsCancellationRequested || session.Closing is not null;
                if (!canceled && token.IsCancellationRequested)
                    failure = ConnectionFailure.FromOpen(session.Definition.Endpoint,
                        new TimeoutException("打开总线超时。", failure?.Cause));
                if (!canceled && failure is null)
                {
                    SetState(entry, entry.Snapshot with { State = BusState.Connected });
                    return new ConnectionResult(null);
                }
                cleanup = BeginClose(entry, session, canceled ? null : failure);
            }
            // 不可取消的系统打开调用可能迟到。保留占用，待其返回后再释放句柄。
            if (session.Opening.IsCompleted) await cleanup.WaitAsync(CloseTimeout).ConfigureAwait(false);
            if (canceled) throw new OperationCanceledException("连接已取消。", failure?.Cause, caller);
            return new ConnectionResult(failure);
        }
        finally
        {
            if (session.Opening.IsCompleted) opening.Dispose();
            else _ = session.Opening.ContinueWith(_ => opening.Dispose(), TaskScheduler.Default);
        }
    }

    public IBytePipe Acquire(Guid busId)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var entry = Find(busId);
            if (entry.Snapshot.State != BusState.Connected || entry.Active is not { } session)
                throw new InvalidOperationException("总线尚未连接。");
            if (entry.Snapshot.IsAcquired) throw new InvalidOperationException("总线已有读写会话。");
            SetState(entry, entry.Snapshot with { IsAcquired = true });
            return new Lease(this, entry, session);
        }
    }

    public Task DisconnectAsync(Guid busId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var entry = Find(busId);
            if (entry.Active is not { } session)
            {
                if (entry.Snapshot.State == BusState.Faulted)
                    SetState(entry, entry.Snapshot with { State = BusState.Disconnected });
                return Task.CompletedTask;
            }
            return BeginClose(entry, session).WaitAsync(CloseTimeout, cancellationToken);
        }
    }

    // 只处理调用方持有的代次，旧管道迟到的 Dispose 不得关闭新连接。
    private Task BeginClose(Entry entry, Session session, ConnectionFailure? failure = null)
    {
        if (entry.Active != session) return Task.CompletedTask;
        if (session.Closing is { IsFaulted: false, IsCanceled: false } pending) return pending;
        SetState(entry, entry.Snapshot with
        {
            State = BusState.Disconnecting, IsAcquired = false, ReleasePending = true,
            LastError = failure?.Message, Failure = failure, FaultedAt = failure is null ? null : DateTimeOffset.UtcNow
        });
        if (session.InFlight == 0) session.Drained.TrySetResult();
        session.Closing = Task.Run(() => CloseCoreAsync(entry, session, failure));
        _ = ObserveCloseAsync(entry, session, session.Closing);
        return session.Closing;
    }

    private async Task ObserveCloseAsync(Entry entry, Session session, Task closing)
    {
        try
        {
            await closing.WaitAsync(CloseTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            void Report(string message, Exception error)
            {
                lock (_gate)
                {
                    if (entry.Active == session && session.Closing == closing)
                        SetState(entry, entry.Snapshot with
                        {
                            State = BusState.Faulted, LastError = message, FaultedAt = DateTimeOffset.UtcNow,
                            Failure = new ConnectionFailure(ConnectionErrorCode.IoError, message, error)
                        });
                }
            }
            if (ex is TimeoutException && !closing.IsCompleted)
            {
                Report("释放超时，仍在等待资源回收。", ex);
                try { await closing.ConfigureAwait(false); }
                catch (Exception late) { Report($"释放连接失败：{late.Message}", late); }
            }
            else Report($"释放连接失败：{ex.Message}", ex);
        }
    }

    private async Task CloseCoreAsync(Entry entry, Session session, ConnectionFailure? failure)
    {
        var cancellation = session.Lifetime.CancelAsync();
        // 打开失败已由 CompleteOpenAsync 传给调用方，此处只回收成功打开的资源。
        await ((Task)session.Opening).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (session.Opening.IsCompletedSuccessfully && session.Opening.Result.Pipe is { } pipe)
            await pipe.DisposeAsync().ConfigureAwait(false);
        await Task.WhenAll(cancellation, session.Drained.Task).ConfigureAwait(false);
        lock (_gate)
        {
            session.Writer.Dispose();
            session.Lifetime.Dispose();
            entry.Active = null;
            SetState(entry, entry.Snapshot with
            {
                State = failure is null ? BusState.Disconnected : BusState.Faulted, ReleasePending = false,
                LastError = failure?.Message, Failure = failure, FaultedAt = failure is null ? null : DateTimeOffset.UtcNow
            });
        }
    }

    private void SetState(Entry entry, BusSnapshot snapshot)
    {
        entry.Snapshot = snapshot;
        if (StateChanged is null) return;
        _notifications.Enqueue(snapshot);
        if (_publishing) return;
        _publishing = true;
        _publisher = Task.Run(() =>
        {
            while (true)
            {
                BusSnapshot next;
                lock (_gate)
                {
                    if (_notifications.Count == 0) { _publishing = false; return; }
                    next = _notifications.Dequeue();
                }
                if (StateChanged is not { } handlers) continue;
                foreach (var handler in Delegate.EnumerateInvocationList(handlers))
                {
                    try { handler(next); }
                    catch (Exception ex) { Trace.TraceError("总线状态通知失败：{0}", ex); }
                }
            }
        });
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return new ValueTask(_shutdown ?? Task.CompletedTask);
            _disposed = true;
            var tasks = _entries.Values.Where(entry => entry.Active is not null)
                .Select(entry => BeginClose(entry, entry.Active!)).ToArray();
            _shutdown = ShutdownAsync(tasks);
            return new ValueTask(_shutdown);
        }
    }

    private async Task ShutdownAsync(Task[] tasks)
    {
        try
        {
            await Task.WhenAll(tasks).WaitAsync(CloseTimeout).ConfigureAwait(false);
            // 切换项目或退出前，先让宿主收到最终状态并写完日志，再解除订阅。
            Task publisher;
            lock (_gate) publisher = _publisher;
            await publisher.WaitAsync(CloseTimeout).ConfigureAwait(false);
        }
        catch
        {
            // 关闭失败会中止项目切换。仍在释放的端点继续保持占用，其他总线允许继续使用。
            lock (_gate) _disposed = false;
            throw;
        }
    }
}
