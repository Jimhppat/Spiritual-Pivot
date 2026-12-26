using SpiritualPivot.Application.Connections;

namespace SpiritualPivot.Application.Devices;

/// <summary>收发失败后丢弃迟到数据，等总线静默。</summary>
public static class BusSilence
{
    public static readonly TimeSpan DefaultQuiet = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan DefaultRecoveryLimit = TimeSpan.FromSeconds(2);

    public static Task WaitAsync(IBytePipe pipe, CancellationToken token) =>
        WaitAsync(pipe, DefaultQuiet, DefaultRecoveryLimit, TimeProvider.System, token);

    public static async Task WaitAsync(IBytePipe pipe, TimeSpan quiet, TimeSpan limit, TimeProvider time, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(pipe.Closed.IsCancellationRequested, pipe);

        var buffer = new byte[256];
        var started = time.GetTimestamp();
        var quietSince = started;
        while (time.GetElapsedTime(quietSince) is var silent && silent < quiet)
        {
            var remaining = quiet - silent;
            if (remaining < TimeSpan.FromMilliseconds(1)) break;

            using var window = CancellationTokenSource.CreateLinkedTokenSource(token, pipe.Closed);
            window.CancelAfter(remaining);
            try
            {
                var count = await pipe.ReadAsync(buffer, window.Token).ConfigureAwait(false);
                if (count == 0) throw new EndOfStreamException("远端已关闭连接。");
            }
            catch (OperationCanceledException ex) when (pipe.Closed.IsCancellationRequested && !token.IsCancellationRequested)
            {
                throw new ObjectDisposedException(nameof(pipe), ex);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException && !token.IsCancellationRequested)
            {
                ObjectDisposedException.ThrowIf(pipe.Closed.IsCancellationRequested, pipe);
                continue;
            }

            quietSince = time.GetTimestamp();
            if (time.GetElapsedTime(started) > limit) throw new IOException("总线持续有数据，无法重新同步。");
        }
    }
}
