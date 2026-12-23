using System.Diagnostics;

namespace SpiritualPivot.Application.Connections;

/// <summary>项目级总线连接与会话生命周期管理器。</summary>
public sealed class ConnectionManager : IConnectionManager
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);
    private readonly ITransportFactory _factory;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, ConnectionEntry> _entries = [];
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

    /// <summary>同步已提交配置；在线只允许改名。</summary>
    public void ApplyDefinitions(IEnumerable<BusDefinition> definitions)
    {
        var buses = definitions.ToArray();
        BusDefinition.Validate(buses);
        var next = buses.ToDictionary(bus => bus.Id);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            foreach (var entry in _entries.Values)
            {
                if (entry.Active is not null && (!next.TryGetValue(entry.Definition.Id, out var bus) ||
                    !entry.Definition.HasSameConnection(bus)))
                    throw new InvalidOperationException($"请先断开总线“{entry.Definition.Name}”。");
            }

            foreach (var removed in _entries.Keys.Except(next.Keys).ToArray()) _entries.Remove(removed);
            foreach (var bus in buses)
            {
                if (_entries.TryGetValue(bus.Id, out var entry) && entry.Definition.HasSameConnection(bus))
                    entry.Definition = bus;
                else
                    _entries[bus.Id] = new ConnectionEntry(bus);
            }
        }
    }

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

            var session = entry.Active = new ConnectionSession(entry.Definition);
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
            return new BusPipeLease(_gate, entry, session, BeginClose, CloseTimeout);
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

    private ConnectionEntry Find(Guid id) => _entries.TryGetValue(id, out var entry)
        ? entry
        : throw new KeyNotFoundException($"未找到已保存的总线：{id:D}。");

    private async Task<ConnectionResult> CompleteOpenAsync(
        ConnectionEntry entry, ConnectionSession session, CancellationTokenSource opening, CancellationToken caller)
    {
        var token = opening.Token;
        try
        {
            ConnectionFailure? failure;
            try { failure = (await session.Opening.WaitAsync(token).ConfigureAwait(false)).Failure; }
            catch (Exception ex) { failure = ConnectionFailure.FromOpen(session.Definition.Endpoint, ex); }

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

    private Task BeginClose(ConnectionEntry entry, ConnectionSession session, ConnectionFailure? failure = null)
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

    private async Task ObserveCloseAsync(ConnectionEntry entry, ConnectionSession session, Task closing)
    {
        try { await closing.WaitAsync(CloseTimeout).ConfigureAwait(false); }
        catch (TimeoutException ex) when (!closing.IsCompleted)
        {
            ReportCloseFailure(entry, session, closing, "释放超时，仍在等待资源回收。", ex);
            try { await closing.ConfigureAwait(false); }
            catch (Exception late) { ReportCloseFailure(entry, session, closing, $"释放连接失败：{late.Message}", late); }
        }
        catch (Exception ex)
        {
            ReportCloseFailure(entry, session, closing, $"释放连接失败：{ex.Message}", ex);
        }
    }

    private void ReportCloseFailure(
        ConnectionEntry entry, ConnectionSession session, Task closing, string message, Exception error)
    {
        lock (_gate)
        {
            if (entry.Active != session || session.Closing != closing) return;
            SetState(entry, entry.Snapshot with
            {
                State = BusState.Faulted, LastError = message, FaultedAt = DateTimeOffset.UtcNow,
                Failure = new ConnectionFailure(ConnectionErrorCode.IoError, message, error)
            });
        }
    }

    private async Task CloseCoreAsync(ConnectionEntry entry, ConnectionSession session, ConnectionFailure? failure)
    {
        var cancellation = session.Lifetime.CancelAsync();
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

    private void SetState(ConnectionEntry entry, BusSnapshot snapshot)
    {
        entry.Snapshot = snapshot;
        if (StateChanged is null) return;
        _notifications.Enqueue(snapshot);
        if (_publishing) return;
        _publishing = true;
        _publisher = Task.Run(PublishLoop);
    }

    private void PublishLoop()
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
    }

    private async Task ShutdownAsync(Task[] tasks)
    {
        try
        {
            await Task.WhenAll(tasks).WaitAsync(CloseTimeout).ConfigureAwait(false);
            Task publisher;
            lock (_gate) publisher = _publisher;
            await publisher.WaitAsync(CloseTimeout).ConfigureAwait(false);
        }
        catch
        {
            lock (_gate) _disposed = false;
            throw;
        }
    }
}
