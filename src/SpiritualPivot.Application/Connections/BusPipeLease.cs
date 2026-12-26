using System.Buffers;
using System.Diagnostics;

namespace SpiritualPivot.Application.Connections;

/// <summary>单次连接的运行时会话状态。</summary>
internal sealed class ConnectionSession(BusDefinition definition)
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

/// <summary>总线运行条目与快照。</summary>
internal sealed class ConnectionEntry(BusDefinition definition)
{
    public BusDefinition Definition = definition;
    public ConnectionSession? Active;
    public BusSnapshot Snapshot = new(definition.Id, BusState.Disconnected, false, 0, null, null, false);
}

/// <summary>单次连接授予的独占字节读写租约。</summary>
internal sealed class BusPipeLease(
    Lock gate,
    ConnectionEntry entry,
    ConnectionSession session,
    Func<ConnectionEntry, ConnectionSession, ConnectionFailure?, Task> beginClose,
    TimeSpan closeTimeout) : IBytePipe
{
    public CancellationToken Closed { get; } = session.Lifetime.Token;

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty) throw new ArgumentException("读取缓冲区不能为空。", nameof(buffer));
        cancellationToken.ThrowIfCancellationRequested();
        Enter(reading: true);

        Task<int>? pending = null;
        byte[]? bytes = null;
        var start = Stopwatch.GetTimestamp();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Closed, cancellationToken);
            timeout.CancelAfter(session.Definition.Timeouts.ReadMs);
            bytes = ArrayPool<byte>.Shared.Rent(buffer.Length);
            pending = session.Pipe.ReadAsync(bytes.AsMemory(0, buffer.Length), timeout.Token).AsTask();

            var count = await AwaitReadAsync(pending, timeout, cancellationToken).ConfigureAwait(false);
            if (count == 0) throw new EndOfStreamException("远端已关闭连接。");

            bytes.AsMemory(0, count).CopyTo(buffer);
            Trace.WriteLine($"总线 {session.Definition.Id:D} 读取 {count} 字节，耗时 {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms。");
            return count;
        }
        catch (OperationCanceledException ex) when (!Closed.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("读取总线超时。", ex);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or TimeoutException))
        {
            Fault(ex);
            throw;
        }
        finally { _ = FinishAsync(true, pending, bytes); }
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Enter(reading: false);

        Task? innerWrite = null;
        byte[]? bytes = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Closed, cancellationToken);
            await session.Writer.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                bytes = ArrayPool<byte>.Shared.Rent(data.Length);
                data.CopyTo(bytes);
                await WriteUnderLockAsync(bytes, data.Length, timeout, cancellationToken, task => innerWrite = task).ConfigureAwait(false);
            }
            finally { session.Writer.Release(); }
        }
        finally { _ = FinishAsync(false, innerWrite, bytes); }
    }

    public ValueTask DisposeAsync()
    {
        lock (gate) return new ValueTask(beginClose(entry, session, null).WaitAsync(closeTimeout));
    }

    private async Task<int> AwaitReadAsync(
        Task<int> pending, CancellationTokenSource timeout, CancellationToken callerToken)
    {
        try { return await pending.WaitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            if (!pending.IsCompleted)
            {
                using var grace = new CancellationTokenSource();
                await Task.WhenAny(pending, Task.Delay(120, grace.Token)).ConfigureAwait(false);
                grace.Cancel();
            }
            if (!pending.IsCompleted)
            {
                var error = new TimeoutException("底层读取未响应取消，正在回收连接。");
                Fault(error);
                callerToken.ThrowIfCancellationRequested();
                throw error;
            }

            return await pending.ConfigureAwait(false);
        }
    }

    private async Task WriteUnderLockAsync(
        byte[] bytes, int length, CancellationTokenSource timeout, CancellationToken callerToken, Action<Task> onStarted)
    {
        lock (gate) ObjectDisposedException.ThrowIf(session.Closing is not null, this);
        timeout.Token.ThrowIfCancellationRequested();
        timeout.CancelAfter(session.Definition.Timeouts.WriteMs);
        var start = Stopwatch.GetTimestamp();
        try
        {
            var writeTask = session.Pipe.WriteAsync(bytes.AsMemory(0, length), timeout.Token).AsTask();
            onStarted(writeTask);
            await writeTask.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var cause = ex is OperationCanceledException && !Closed.IsCancellationRequested && !callerToken.IsCancellationRequested
                ? new TimeoutException("写入总线超时。", ex) : ex;
            var error = new BusWriteException(session.Definition.Id, cause);
            Fault(error);
            throw error;
        }

        Trace.WriteLine($"总线 {session.Definition.Id:D} 已提交 {length} 字节，耗时 {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms。");
    }

    private void Enter(bool reading)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(entry.Active != session || session.Closing is not null, this);
            if (reading && session.Reading) throw new InvalidOperationException("同一管道只允许一个正在进行的读取。");
            if (reading) session.Reading = true;
            session.InFlight++;
        }
    }

    private async Task FinishAsync(bool reading, Task? pending, byte[]? bytes)
    {
        if (pending is not null) await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (bytes is not null) ArrayPool<byte>.Shared.Return(bytes);
        lock (gate)
        {
            if (reading) session.Reading = false;
            if (--session.InFlight == 0 && session.Closing is not null) session.Drained.TrySetResult();
        }
    }

    private void Fault(Exception error)
    {
        // 系统异常多为英文，界面给中文原因，原文随异常入日志。
        var message = error is BusWriteException or EndOfStreamException or TimeoutException
            ? error.Message : "连接已中断，请检查接线、转换器和设备电源。";
        var failure = new ConnectionFailure(ConnectionErrorCode.ConnectionLost, message, error);
        lock (gate) beginClose(entry, session, failure);
    }
}
