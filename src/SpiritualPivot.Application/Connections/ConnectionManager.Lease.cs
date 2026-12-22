using System.Buffers;
using System.Diagnostics;

namespace SpiritualPivot.Application.Connections;

public sealed partial class ConnectionManager
{
    private sealed class Lease(ConnectionManager owner, Entry entry, Session session) : IBytePipe
    {
        public CancellationToken Closed { get; } = session.Lifetime.Token;

        private void Enter(bool reading)
        {
            lock (owner._gate)
            {
                ObjectDisposedException.ThrowIf(entry.Active != session || session.Closing is not null, this);
                if (reading && session.Reading) throw new InvalidOperationException("同一管道只允许一个正在进行的读取。");
                if (reading) session.Reading = true;
                session.InFlight++;
            }
        }

        // 超时后调用方可以立即复用自己的内存。驱动仍持有的缓冲区必须随底层操作一起回收。
        private async Task FinishAsync(bool reading, Task? pending, byte[]? bytes)
        {
            if (pending is not null) await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (bytes is not null) ArrayPool<byte>.Shared.Return(bytes);
            lock (owner._gate)
            {
                if (reading) session.Reading = false;
                if (--session.InFlight == 0 && session.Closing is not null) session.Drained.TrySetResult();
            }
        }

        private void Fault(Exception error)
        {
            var failure = new ConnectionFailure(ConnectionErrorCode.ConnectionLost, error.Message, error);
            lock (owner._gate) owner.BeginClose(entry, session, failure);
        }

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
                int count;
                try { count = await pending.WaitAsync(timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    // 给短时串口读取留出退出窗口。仍挂起时撤销本代，防止迟到的读抢走下一帧。
                    if (!pending.IsCompleted) await Task.WhenAny(pending, Task.Delay(120)).ConfigureAwait(false);
                    if (!pending.IsCompleted)
                    {
                        var error = new TimeoutException("底层读取未响应取消，正在回收连接。");
                        Fault(error);
                        cancellationToken.ThrowIfCancellationRequested();
                        throw error;
                    }
                    count = await pending.ConfigureAwait(false);
                }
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
            Task? pending = null;
            byte[]? bytes = null;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Closed, cancellationToken);
                await session.Writer.WaitAsync(timeout.Token).ConfigureAwait(false);
                try
                {
                    // 排队期间取消不触发发送。进入适配器后即使超时也不得重发。
                    bytes = ArrayPool<byte>.Shared.Rent(data.Length);
                    data.CopyTo(bytes);
                    lock (owner._gate) ObjectDisposedException.ThrowIf(session.Closing is not null, this);
                    timeout.Token.ThrowIfCancellationRequested();
                    timeout.CancelAfter(session.Definition.Timeouts.WriteMs);
                    var start = Stopwatch.GetTimestamp();
                    try
                    {
                        pending = session.Pipe.WriteAsync(bytes.AsMemory(0, data.Length), timeout.Token).AsTask();
                        await pending.WaitAsync(timeout.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        var cause = ex is OperationCanceledException && !Closed.IsCancellationRequested &&
                            !cancellationToken.IsCancellationRequested ? new TimeoutException("写入总线超时。", ex) : ex;
                        var error = new BusWriteException(session.Definition.Id, cause);
                        Fault(error);
                        throw error;
                    }
                    Trace.WriteLine($"总线 {session.Definition.Id:D} 已提交 {data.Length} 字节，耗时 {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms。");
                }
                finally { session.Writer.Release(); }
            }
            finally { _ = FinishAsync(false, pending, bytes); }
        }

        public ValueTask DisposeAsync()
        {
            lock (owner._gate) return new ValueTask(owner.BeginClose(entry, session).WaitAsync(CloseTimeout));
        }
    }
}
