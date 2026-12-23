namespace SpiritualPivot.Application.Connections;

public static class ConnectionManagerExtensions
{
    /// <summary>未连接时临时打开，用完恢复原来的状态。</summary>
    public static async Task<T> UseAsync<T>(this IConnectionManager manager, Guid busId, Func<IBytePipe, Task<T>> action,
        CancellationToken cancellationToken)
    {
        // 离开界面线程，收发不受界面繁忙影响。
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var wasConnected = manager.GetSnapshot(busId).State == BusState.Connected;
        if ((await manager.TryConnectAsync(busId, cancellationToken).ConfigureAwait(false)).Failure is { } failure)
            throw new IOException(failure.Message, failure.Cause);

        var pipe = manager.Acquire(busId);
        try { return await action(pipe).ConfigureAwait(false); }
        finally
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            if (wasConnected) await manager.TryConnectAsync(busId, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
