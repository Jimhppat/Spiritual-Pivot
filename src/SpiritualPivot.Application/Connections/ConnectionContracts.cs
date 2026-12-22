using SpiritualPivot.Kernel.Connections;

namespace SpiritualPivot.Application.Connections;

public enum BusState { Disconnected, Connecting, Connected, Disconnecting, Faulted }

public sealed record BusSnapshot(Guid BusId, BusState State, bool IsAcquired, long Generation,
    string? LastError, DateTimeOffset? FaultedAt, bool ReleasePending)
{
    public ConnectionFailure? Failure { get; init; }
}

public interface IConnectionManager : IAsyncDisposable
{
    BusSnapshot GetSnapshot(Guid busId);
    event Action<BusSnapshot>? StateChanged;
    Task<ConnectionResult> TryConnectAsync(Guid busId, CancellationToken cancellationToken = default);
    Task ConnectAsync(Guid busId, CancellationToken cancellationToken = default);
    Task DisconnectAsync(Guid busId, CancellationToken cancellationToken = default);
    IBytePipe Acquire(Guid busId);
}

/// <summary>一条连接的独占字节流。读返回实际长度，写完成仅表示本地提交，释放会结束当前连接。</summary>
public interface IBytePipe : IAsyncDisposable
{
    CancellationToken Closed { get; }
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default);
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);
}

public interface ITransportFactory
{
    ValueTask<IBytePipe> OpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken);

    async ValueTask<TransportOpenResult> TryOpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken) =>
        new(await OpenAsync(endpoint, cancellationToken).ConfigureAwait(false));
}

/// <summary>已进入传输层的写操作失败，无法确认对端收到多少字节。调用方必须先核对设备状态。</summary>
public sealed class BusWriteException(Guid busId, Exception cause)
    : IOException($"写入失败，数据可能已发送，未自动重发。{cause.Message}", cause)
{
    public Guid BusId { get; } = busId;
}
