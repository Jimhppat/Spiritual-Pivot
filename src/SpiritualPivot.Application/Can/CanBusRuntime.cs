using System.Collections.Frozen;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Can;

namespace SpiritualPivot.Application.Can;

/// <summary>收发分离的 CAN 总线运行时，支持解包缓存与请求应答。</summary>
public sealed class CanBusRuntime : IAsyncDisposable
{
    private readonly record struct TxRequest(CanFrame Frame, CancellationToken CancellationToken, TaskCompletionSource Completion);

    private sealed class PendingRequest(Func<CanFrame, bool> predicate)
    {
        public readonly Func<CanFrame, bool> Predicate = predicate;
        public readonly TaskCompletionSource<CanFrame> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ICanBus _bus;
    private readonly CanProtocol _protocol;
    private readonly Action<CanDecodedMessage>? _onMessage;
    private readonly Action<CanFrame>? _onUnknownFrame;
    private readonly TimeProvider _time;
    private readonly DateTimeOffset _origin;
    private readonly long _originTimestamp;
    private readonly FrozenDictionary<(uint Id, bool IsExtended), int> _indexById;
    private readonly FrozenDictionary<string, int> _indexByName;
    private readonly CanMessageSpec[] _specs;
    private readonly CanDecodedMessage?[] _latest;
    private readonly Channel<TxRequest> _txQueue;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _waiterGate = new();
    private readonly Lock _disposeGate = new();
    private readonly List<PendingRequest> _waiters = [];
    private readonly Task _rxTask;
    private readonly Task _txTask;
    private Task? _disposeTask;
    private int _ended;
    private int _disposed;

    public CanBusRuntime(
        ICanBus bus,
        CanProtocol protocol,
        Action<CanDecodedMessage>? onMessage = null,
        Action<CanFrame>? onUnknownFrame = null,
        TimeProvider? timeProvider = null)
    {
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _protocol = protocol ?? throw new ArgumentNullException(nameof(protocol));
        _onMessage = onMessage;
        _onUnknownFrame = onUnknownFrame;
        _time = timeProvider ?? TimeProvider.System;
        _origin = timeProvider is null ? SteadyClock.UtcNow : _time.GetUtcNow();
        _originTimestamp = _time.GetTimestamp();

        _specs = [.. protocol.Messages];
        _latest = new CanDecodedMessage?[_specs.Length];
        _indexById = _specs.Index().ToFrozenDictionary(static p => (p.Item.ArbitrationId, p.Item.IsExtended), static p => p.Index);
        _indexByName = _specs.Index().ToFrozenDictionary(static p => p.Item.Name, static p => p.Index, StringComparer.Ordinal);

        _txQueue = Channel.CreateUnbounded<TxRequest>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
        _rxTask = Task.Run(RxLoopAsync);
        _txTask = Task.Run(TxLoopAsync);
        Completion = Task.WhenAll(_rxTask, _txTask);
    }

    /// <summary>收发循环均退出并排空队列后完成，供上层重连。</summary>
    public Task Completion { get; }

    /// <summary>按帧标识无锁读取未过期最新解码快照。</summary>
    public bool TryGetLatest(uint arbitrationId, bool isExtended, TimeSpan maxAge, [NotNullWhen(true)] out CanDecodedMessage? message) =>
        TryGetLatestAt(_indexById.TryGetValue((arbitrationId, isExtended), out var idx) ? idx : -1, maxAge, out message);

    /// <summary>按报文名无锁读取未过期最新解码快照。</summary>
    public bool TryGetLatest(string messageName, TimeSpan maxAge, [NotNullWhen(true)] out CanDecodedMessage? message)
    {
        ArgumentNullException.ThrowIfNull(messageName);
        return TryGetLatestAt(_indexByName.TryGetValue(messageName, out var idx) ? idx : -1, maxAge, out message);
    }

    /// <summary>将原始 CAN 帧加入串行发送队列并等待发送结果。</summary>
    public Task SendAsync(CanFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _ended) != 0)
            return Task.FromException(CreateStoppedException());
        return SendCoreAsync(frame, cancellationToken);
    }

    /// <summary>按协议名打包信号并加入串行发送队列。</summary>
    public Task SendAsync(string messageName, IReadOnlyDictionary<string, double> signals, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messageName);
        var spec = _protocol.FindByName(messageName)
            ?? throw new KeyNotFoundException($"协议“{_protocol.Name}”中不存在报文“{messageName}”。");
        return SendAsync(CanSignalCodec.Encode(spec, signals), cancellationToken);
    }

    /// <summary>先登记应答匹配再发送，超时覆盖发送与等待全过程。</summary>
    public async Task<CanFrame> RequestAsync(
        CanFrame request,
        Func<CanFrame, bool> matchResponse,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(matchResponse);
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "超时时间必须大于 0。");
        cancellationToken.ThrowIfCancellationRequested();

        var waiter = RegisterWaiter(matchResponse);
        try
        {
            using var timeoutCts = new CancellationTokenSource(timeout, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, cancellationToken);
            try
            {
                await SendAsync(request, linked.Token).ConfigureAwait(false);
                return await waiter.Completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"CAN 请求在 {timeout.TotalMilliseconds:0} ms 内超时。");
            }
        }
        finally
        {
            waiter.Completion.TrySetCanceled();
            RemoveWaiter(waiter);
            if (waiter.Completion.Task.IsFaulted) _ = waiter.Completion.Task.Exception;
        }
    }

    /// <summary>幂等停止收发循环，不释放由调用方持有的总线。</summary>
    public ValueTask DisposeAsync()
    {
        Task task;
        lock (_disposeGate) task = _disposeTask ??= DisposeCoreAsync();
        return new ValueTask(task);
    }

    private DateTimeOffset Now() => _origin + _time.GetElapsedTime(_originTimestamp);

    private bool TryGetLatestAt(int idx, TimeSpan maxAge, [NotNullWhen(true)] out CanDecodedMessage? message)
    {
        if (maxAge < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maxAge), maxAge, "最大有效期不能为负数。");
        if (idx < 0 || Volatile.Read(ref _ended) != 0)
        {
            message = null;
            return false;
        }
        var candidate = Volatile.Read(ref _latest[idx]);
        if (candidate is null || Now() - candidate.ReceivedAt > maxAge)
        {
            message = null;
            return false;
        }
        message = candidate;
        return true;
    }

    private async Task SendCoreAsync(CanFrame frame, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(
                static (state, token) => ((TaskCompletionSource)state!).TrySetCanceled(token), tcs)
            : default;

        if (!_txQueue.Writer.TryWrite(new(frame, cancellationToken, tcs)))
            throw CreateStoppedException();
        await tcs.Task.ConfigureAwait(false);
    }

    private PendingRequest RegisterWaiter(Func<CanFrame, bool> matchResponse)
    {
        var waiter = new PendingRequest(matchResponse);
        lock (_waiterGate)
        {
            if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _ended) != 0)
                throw CreateStoppedException();
            _waiters.Add(waiter);
        }
        return waiter;
    }

    private bool RemoveWaiter(PendingRequest waiter) { lock (_waiterGate) return _waiters.Remove(waiter); }

    private async Task TxLoopAsync()
    {
        CancellationTokenSource? stop = null;
        try
        {
            stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, _bus.Closed);
            await foreach (var req in _txQueue.Reader.ReadAllAsync(stop.Token).ConfigureAwait(false))
            {
                if (req.CancellationToken.IsCancellationRequested)
                {
                    req.Completion.TrySetCanceled(req.CancellationToken);
                    continue;
                }
                if (!await ExecuteSendAsync(req, stop.Token).ConfigureAwait(false)) break;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException || stop?.IsCancellationRequested == true) { }
        catch (Exception ex) { Trace.TraceError("[SpiritualPivot] CAN 发送循环异常停止：{0}", ex); }
        finally
        {
            stop?.Dispose();
            TerminateRuntime();
        }
    }

    private async Task<bool> ExecuteSendAsync(TxRequest req, CancellationToken stopToken)
    {
        CancellationTokenSource? linked = null;
        var sendToken = stopToken;
        if (req.CancellationToken.CanBeCanceled)
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(stopToken, req.CancellationToken);
            sendToken = linked.Token;
        }
        try
        {
            await _bus.SendAsync(req.Frame, sendToken).ConfigureAwait(false);
            req.Completion.TrySetResult();
            return true;
        }
        catch (OperationCanceledException) when (req.CancellationToken.IsCancellationRequested && !stopToken.IsCancellationRequested)
        {
            req.Completion.TrySetCanceled(req.CancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
            FailObserved(req.Completion, CreateStoppedException());
            return false;
        }
        catch (Exception ex)
        {
            FailObserved(req.Completion, ex);
            return true;
        }
        finally
        {
            linked?.Dispose();
        }
    }

    private async Task RxLoopAsync()
    {
        CancellationTokenSource? stop = null;
        try
        {
            stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, _bus.Closed);
            while (!stop.IsCancellationRequested)
            {
                var frame = await _bus.ReceiveAsync(stop.Token).ConfigureAwait(false);
                DispatchWaiters(frame);
                DecodeAndPublish(frame);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException || stop?.IsCancellationRequested == true) { }
        catch (Exception ex) { Trace.TraceError("[SpiritualPivot] CAN 接收循环异常停止：{0}", ex); }
        finally
        {
            stop?.Dispose();
            TerminateRuntime();
        }
    }

    private void TerminateRuntime()
    {
        Volatile.Write(ref _ended, 1);
        CancelStopSafe();
        _txQueue.Writer.TryComplete();
        var error = CreateStoppedException();
        while (_txQueue.Reader.TryRead(out var leftover)) FailObserved(leftover.Completion, error);
        FailAllWaiters(error);
    }

    private void DispatchWaiters(CanFrame frame)
    {
        PendingRequest[] snapshot;
        lock (_waiterGate)
        {
            if (_waiters.Count == 0) return;
            snapshot = [.. _waiters];
        }

        foreach (var waiter in snapshot)
        {
            try
            {
                if (!waiter.Predicate(frame)) continue;
                if (RemoveWaiter(waiter) && waiter.Completion.TrySetResult(frame)) return;
            }
            catch (Exception ex)
            {
                if (RemoveWaiter(waiter)) FailObserved(waiter.Completion, ex);
            }
        }
    }

    private void DecodeAndPublish(CanFrame frame)
    {
        if (!_indexById.TryGetValue((frame.ArbitrationId, frame.IsExtended), out var idx))
        {
            if (_onUnknownFrame is not null) NotifySafe(_onUnknownFrame, frame, "未知帧回调");
            return;
        }

        CanDecodedMessage decoded;
        try { decoded = CanSignalCodec.Decode(_specs[idx], frame, Now()); }
        catch (Exception ex)
        {
            Trace.TraceWarning("[SpiritualPivot] CAN 报文“{0}”解码失败：{1}", _specs[idx].Name, ex.Message);
            return;
        }

        Volatile.Write(ref _latest[idx], decoded);
        if (_onMessage is not null) NotifySafe(_onMessage, decoded, "解码消息回调");
    }

    private void FailAllWaiters(Exception error)
    {
        PendingRequest[] remaining;
        lock (_waiterGate) { remaining = [.. _waiters]; _waiters.Clear(); }
        foreach (var waiter in remaining) FailObserved(waiter.Completion, error);
    }

    private Exception CreateStoppedException() => Volatile.Read(ref _disposed) != 0
        ? new ObjectDisposedException(nameof(CanBusRuntime))
        : new InvalidOperationException("CAN 总线运行已停止。");

    private void CancelStopSafe() { try { _stop.Cancel(); } catch (ObjectDisposedException) { } }

    private async Task DisposeCoreAsync()
    {
        Volatile.Write(ref _disposed, 1);
        Volatile.Write(ref _ended, 1);
        CancelStopSafe();
        _txQueue.Writer.TryComplete();
        try { await Completion.ConfigureAwait(false); }
        finally { _stop.Dispose(); }
    }

    private static void NotifySafe<T>(Action<T> callback, T item, string label)
    {
        try { callback(item); }
        catch (Exception ex) { Trace.TraceError("[SpiritualPivot] CAN {0}异常：{1}", label, ex); }
    }

    private static void FailObserved(TaskCompletionSource tcs, Exception ex) { if (tcs.TrySetException(ex)) _ = tcs.Task.Exception; }
    private static void FailObserved<T>(TaskCompletionSource<T> tcs, Exception ex) { if (tcs.TrySetException(ex)) _ = tcs.Task.Exception; }
}
