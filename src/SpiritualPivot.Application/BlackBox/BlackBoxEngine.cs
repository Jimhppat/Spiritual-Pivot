using System.Diagnostics;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Application.BlackBox;

/// <summary>黑匣子引擎：非阻塞入队、分级刷盘与过载保命。</summary>
public sealed class BlackBoxEngine : IBlackBoxRecorder, IAsyncDisposable
{
    private readonly IBlackBoxSink _sink;
    private readonly TimeProvider _time;
    private readonly TimeSpan _flushInterval;
    private readonly int _batchSize;
    private readonly int _normalCapacity;
    private readonly int _priorityCapacity;
    private readonly Lock _gate = new();
    private readonly BlackBoxRing _ring;
    private readonly Queue<BlackBoxEvent> _normalQueue = new();
    private readonly Queue<BlackBoxEvent> _priorityQueue = new();
    private readonly List<TaskCompletionSource> _flushWaiters = [];
    private readonly SemaphoreSlim _wake = new(0);
    private readonly Task _consumer;

    private Guid? _projectId;
    private bool _isSimulated;
    private long _sequence;
    private long _droppedNormal;
    private long _droppedPriority;
    private bool _urgent;
    private bool _stopped;
    private bool _disposed;
    private bool _sinkFailing;
    private int _shutdownRetries = 1;
    private Task? _disposeTask;

    public BlackBoxEngine(
        IBlackBoxSink sink,
        int ringCapacity = BlackBoxRing.DefaultCapacity,
        int normalQueueCapacity = 4096,
        int priorityQueueCapacity = 2048,
        int batchSize = 64,
        TimeSpan? flushInterval = null,
        TimeProvider? timeProvider = null)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        if (normalQueueCapacity < 1) throw new ArgumentOutOfRangeException(nameof(normalQueueCapacity));
        if (priorityQueueCapacity < 1) throw new ArgumentOutOfRangeException(nameof(priorityQueueCapacity));
        if (batchSize < 1) throw new ArgumentOutOfRangeException(nameof(batchSize));

        _ring = new BlackBoxRing(ringCapacity);
        _normalCapacity = normalQueueCapacity;
        _priorityCapacity = priorityQueueCapacity;
        _batchSize = batchSize;
        _flushInterval = flushInterval ?? TimeSpan.FromMilliseconds(200);
        _time = timeProvider ?? TimeProvider.System;
        RunId = Guid.CreateVersion7();
        _consumer = Task.Run(ConsumeLoopAsync);
    }

    public Guid RunId { get; }

    public event Action<BlackBoxEvent>? Recorded;

    public void SetContext(Guid? projectId, bool isSimulated) { lock (_gate) (_projectId, _isSimulated) = (projectId, isSimulated); }

    public BlackBoxEvent Record(BlackBoxRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        BlackBoxEvent ev;
        lock (_gate)
        {
            ev = CreateEventLocked(record);
            _ring.Add(ev);
            if (!_stopped && EnqueueLocked(ev)) SignalConsumerLocked();
        }

        NotifyRecorded(ev);
        return ev;
    }

    public IReadOnlyList<BlackBoxEvent> GetRecent() { lock (_gate) return _ring.Snapshot(); }
    public IReadOnlyList<BlackBoxEvent> CaptureTail(int count) { lock (_gate) return _ring.CaptureTail(count); }
    public IReadOnlyList<BlackBoxEvent> CaptureWindow(long centerSequence, int before, int after) { lock (_gate) return _ring.CaptureWindow(centerSequence, before, after); }
    public IReadOnlyList<BlackBoxEvent> GetByTarget(Guid targetId) { lock (_gate) return _ring.GetByTarget(targetId); }

    /// <summary>等待当前已入队事件全部提交落盘。</summary>
    public Task FlushAsync(CancellationToken cancellationToken = default)
    {
        TaskCompletionSource waiter;
        lock (_gate)
        {
            if (_stopped) return _consumer.WaitAsync(cancellationToken);
            waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _flushWaiters.Add(waiter);
            _urgent = true;
            SignalConsumerLocked();
        }

        return waiter.Task.WaitAsync(cancellationToken);
    }

    /// <summary>崩溃退出前限时同步抢救未落盘事件。</summary>
    public void FlushSync(TimeSpan timeout)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            FlushAsync(cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { Trace.TraceWarning("[SpiritualPivot] 黑匣子同步刷盘超时。"); }
        catch (Exception ex) { Trace.TraceError("[SpiritualPivot] 黑匣子同步刷盘未完成：{0}", ex); }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposeTask is null) { (_stopped, _urgent) = (true, true); SignalConsumerLocked(); _disposeTask = DisposeCoreAsync(); }
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        await _consumer.ConfigureAwait(false);
        await _sink.DisposeAsync().ConfigureAwait(false);
        lock (_gate) _disposed = true;
        _wake.Dispose();
    }

    private BlackBoxEvent CreateEventLocked(BlackBoxRecord record) => new(
        ++_sequence, RunId, _time.GetUtcNow(), _time.GetTimestamp(),
        _isSimulated, _projectId, record.Category, record.Severity,
        record.Action, record.Summary, record.TargetId, record.TargetName, record.DetailJson);

    private bool EnqueueLocked(BlackBoxEvent ev)
    {
        if (ev.IsPriority)
        {
            if (_priorityQueue.Count >= _priorityCapacity)
            {
                _priorityQueue.Dequeue();
                _droppedPriority++;
            }

            _priorityQueue.Enqueue(ev);
            _urgent = true;
            return true;
        }

        if (_normalQueue.Count >= _normalCapacity)
        {
            _droppedNormal++;
            return false;
        }

        _normalQueue.Enqueue(ev);
        return _normalQueue.Count + _priorityQueue.Count >= _batchSize;
    }

    private void SignalConsumerLocked() { if (!_disposed && _wake.CurrentCount == 0) _wake.Release(); }

    private async Task ConsumeLoopAsync()
    {
        try
        {
            while (true)
            {
                if (!ShouldDrainNow()) await _wake.WaitAsync(_flushInterval).ConfigureAwait(false);
                var (batch, dropNotice, dropNormal, dropPriority, waiters) = DrainBatch();
                if (dropNotice is not null) NotifyRecorded(dropNotice);
                if (batch.Count > 0) await PersistBatchAsync(batch, dropNormal, dropPriority).ConfigureAwait(false);
                foreach (var waiter in waiters) waiter.TrySetResult();
                if (IsDrainedAndStopped()) return;
            }
        }
        catch (Exception ex) { Trace.TraceError("[SpiritualPivot] 黑匣子消费线程异常终止：{0}", ex); }
        finally { ReleaseAllFlushWaiters(); }
    }

    private void ReleaseAllFlushWaiters()
    {
        TaskCompletionSource[] remaining;
        lock (_gate) { remaining = [.. _flushWaiters]; _flushWaiters.Clear(); }
        foreach (var waiter in remaining) waiter.TrySetResult();
    }

    private void NotifyRecorded(BlackBoxEvent ev)
    {
        if (Recorded is not { } handlers) return;
        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            try { handler(ev); }
            catch (Exception ex) { Trace.TraceError("[SpiritualPivot] 黑匣子事件订阅回调失败：{0}", ex); }
        }
    }

    private bool IsDrainedAndStopped() { lock (_gate) return _stopped && _priorityQueue.Count == 0 && _normalQueue.Count == 0; }

    private bool ShouldDrainNow()
    {
        lock (_gate)
        {
            if (_stopped) return true;
            if (_sinkFailing) return false;
            return _urgent || _flushWaiters.Count > 0 ||
                   _priorityQueue.Count + _normalQueue.Count >= _batchSize;
        }
    }

    private (List<BlackBoxEvent> Batch, BlackBoxEvent? DropNotice, long DropNormal, long DropPriority, TaskCompletionSource[] Waiters) DrainBatch()
    {
        lock (_gate)
        {
            _urgent = false;
            var batch = new List<BlackBoxEvent>(_batchSize + 1);
            while (batch.Count < _batchSize && (_priorityQueue.Count > 0 || _normalQueue.Count > 0))
            {
                var takePriority = _normalQueue.Count == 0 ||
                    (_priorityQueue.Count > 0 && _priorityQueue.Peek().Sequence < _normalQueue.Peek().Sequence);
                batch.Add(takePriority ? _priorityQueue.Dequeue() : _normalQueue.Dequeue());
            }

            BlackBoxEvent? dropNotice = null;
            long dropNormal = 0, dropPriority = 0;
            if (!_sinkFailing && (_droppedNormal > 0 || _droppedPriority > 0))
            {
                (dropNormal, dropPriority) = (_droppedNormal, _droppedPriority);
                dropNotice = CreateDropNoticeLocked();
                batch.Add(dropNotice);
            }

            var hasMore = _priorityQueue.Count > 0 || _normalQueue.Count > 0;
            var waiters = hasMore || _flushWaiters.Count == 0 ? [] : _flushWaiters.ToArray();
            if (waiters.Length > 0) _flushWaiters.Clear();
            return (batch, dropNotice, dropNormal, dropPriority, waiters);
        }
    }

    private BlackBoxEvent CreateDropNoticeLocked()
    {
        var normal = _droppedNormal;
        var priority = _droppedPriority;
        (_droppedNormal, _droppedPriority) = (0, 0);
        var summary = $"过载丢弃常规事件 {normal} 条" + (priority > 0 ? $"、高优事件 {priority} 条" : string.Empty);
        var ev = CreateEventLocked(new BlackBoxRecord(
            BlackBoxCategory.System, BlackBoxSeverity.Warning, "BlackBox.Dropped", summary));
        _ring.Add(ev);
        return ev;
    }

    private async Task PersistBatchAsync(List<BlackBoxEvent> batch, long dropNormal, long dropPriority)
    {
        try
        {
            await _sink.AppendBatchAsync(batch).ConfigureAwait(false);
            if (_sinkFailing)
            {
                lock (_gate)
                {
                    _sinkFailing = false;
                    if (_droppedNormal > 0 || _droppedPriority > 0) SignalConsumerLocked();
                }
                Trace.TraceInformation("[SpiritualPivot] 黑匣子落盘已恢复。");
            }
        }
        catch (Exception ex)
        {
            if (!_sinkFailing) Trace.TraceError("[SpiritualPivot] 黑匣子落盘失败：{0}", ex);
            lock (_gate) _sinkFailing = true;
            RequeuePriorityOrCountDropped(batch, dropNormal, dropPriority);
        }
    }

    private void RequeuePriorityOrCountDropped(List<BlackBoxEvent> failed, long dropNormal, long dropPriority)
    {
        lock (_gate)
        {
            if (_stopped)
            {
                if (_shutdownRetries <= 0) return;
                _shutdownRetries--;
            }

            var surviving = new List<BlackBoxEvent>();
            foreach (var ev in failed)
            {
                if (ev.Action == "BlackBox.Dropped") continue;
                if (ev.IsPriority) surviving.Add(ev);
                else _droppedNormal++;
            }
            _droppedNormal += dropNormal;
            _droppedPriority += dropPriority;

            while (_priorityQueue.Count > 0) surviving.Add(_priorityQueue.Dequeue());
            var skip = Math.Max(0, surviving.Count - _priorityCapacity);
            _droppedPriority += skip;
            for (var i = skip; i < surviving.Count; i++) _priorityQueue.Enqueue(surviving[i]);
        }
    }
}
