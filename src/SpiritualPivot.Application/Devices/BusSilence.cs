using SpiritualPivot.Application.Connections;

namespace SpiritualPivot.Application.Devices;

/// <summary>收发失败后丢弃迟到数据，等总线静默。</summary>
internal static class BusSilence
{
    public static async Task WaitAsync(IBytePipe pipe, TimeSpan quiet, TimeSpan limit, TimeProvider time, CancellationToken token)
    {
        var buffer = new byte[256];
        var started = time.GetTimestamp();
        var quietSince = started;
        while (time.GetElapsedTime(quietSince) is var silent && silent < quiet)
        {
            using var window = CancellationTokenSource.CreateLinkedTokenSource(token);
            window.CancelAfter(quiet - silent);
            try { await pipe.ReadAsync(buffer, window.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException && !token.IsCancellationRequested) { continue; }

            quietSince = time.GetTimestamp();
            if (time.GetElapsedTime(started) > limit) throw new IOException("总线持续有数据，无法重新同步。");
        }
    }
}
