using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Application.Connections;

/// <summary>项目全部物理总线的聚合连接状态。</summary>
public enum CommunicationState
{
    /// <summary>尚未配置任何物理总线。</summary>
    NoBuses,

    /// <summary>全部总线已断开。</summary>
    Disconnected,

    /// <summary>正在连接一条或多条总线。</summary>
    Connecting,

    /// <summary>全部已配置总线均已连接。</summary>
    Connected,

    /// <summary>部分总线已连接，其余未连或故障。</summary>
    PartiallyConnected,

    /// <summary>正在断开一条或多条总线。</summary>
    Disconnecting,

    /// <summary>无已连接总线，且至少一条故障。</summary>
    Faulted
}

/// <summary>一条总线上模块的应答延迟，取最慢一台。</summary>
/// <param name="WasOnline">本次连接中是否有模块应答过。</param>
public sealed record BusLatency(TimeSpan? Slowest, int Responded, int Total, bool WasOnline = false);

/// <summary>综合连接与模块应答得出的总线状况。</summary>
public enum BusLink
{
    /// <summary>没有发起连接，或已主动断开。</summary>
    NotConnected,

    Connecting,

    /// <summary>已连接，第一轮延迟还没测完。</summary>
    Measuring,

    /// <summary>已连接，且模块有应答或没有挂模块。</summary>
    Online,

    /// <summary>发起了连接，但没有连上或从未应答。</summary>
    TimedOut,

    /// <summary>连上之后中途断开或不再应答。</summary>
    Lost,

    /// <summary>串口被其他程序占用。</summary>
    Occupied,

    Disconnecting
}

/// <summary>面向前端的单条总线只读状态。</summary>
public sealed record BusStatus(
    Guid BusId,
    string Name,
    string Kind,
    string EndpointSummary,
    BusState State,
    bool IsAcquired,
    bool ReleasePending,
    string? LastError,
    ConnectionFailure? Failure,
    BusLatency? Latency = null)
{
    public BusLink Link => State switch
    {
        BusState.Disconnected => BusLink.NotConnected,
        BusState.Connecting => BusLink.Connecting,
        BusState.Connected => Latency switch
        {
            null => BusLink.Measuring,
            { Total: 0 } or { Responded: > 0 } => BusLink.Online,
            { WasOnline: true } => BusLink.Lost,
            _ => BusLink.TimedOut
        },
        BusState.Faulted when !ReleasePending => Failure?.Code switch
        {
            ConnectionErrorCode.AccessDenied => BusLink.Occupied,
            ConnectionErrorCode.ConnectionLost => BusLink.Lost,
            _ => BusLink.TimedOut
        },
        _ => BusLink.Disconnecting
    };
}

/// <summary>面向前端的项目通讯聚合快照。</summary>
public sealed record CommunicationSnapshot(
    CommunicationState State,
    IReadOnlyList<BusStatus> Buses)
{
    public int TotalCount => Buses.Count;
    public int ConnectedCount => Buses.Count(static bus => bus.State == BusState.Connected);
    public int FaultedCount => Buses.Count(static bus => bus.State == BusState.Faulted);
    public bool CanConnect => State is CommunicationState.Disconnected
        or CommunicationState.PartiallyConnected or CommunicationState.Faulted;
    public bool CanDisconnect => State is CommunicationState.Connecting
        or CommunicationState.Connected or CommunicationState.PartiallyConnected or CommunicationState.Faulted;
}

/// <summary>单条总线在批量连接或断开中的执行结果。</summary>
public sealed record BusActionOutcome(
    Guid BusId,
    string BusName,
    bool Succeeded,
    ConnectionFailure? Failure = null,
    string? ErrorMessage = null,
    bool Canceled = false);

/// <summary>批量连接或断开的汇总结果。</summary>
public sealed record CommunicationBatchResult(IReadOnlyList<BusActionOutcome> Outcomes)
{
    public bool AllSucceeded => Outcomes.All(static item => item.Succeeded);
    public int SucceededCount => Outcomes.Count(static item => item.Succeeded);
    public int FailedCount => Outcomes.Count(static item => !item.Succeeded);
}

/// <summary>面向前端的物理总线一键连接与断开服务。</summary>
public interface IBusCommunicationService : IAsyncDisposable
{
    /// <summary>获取当前聚合状态与逐条总线快照。</summary>
    CommunicationSnapshot GetSnapshot();

    /// <summary>任一总线状态或配置变更时触发。</summary>
    event Action<CommunicationSnapshot>? StateChanged;

    /// <summary>并发连接尚未连接的总线，except 除外。</summary>
    Task<CommunicationBatchResult> ConnectAllAsync(IReadOnlySet<Guid>? except = null, CancellationToken cancellationToken = default);

    /// <summary>取消在途连接并并发断开全部总线。</summary>
    Task<CommunicationBatchResult> DisconnectAllAsync(CancellationToken cancellationToken = default);

    /// <summary>连接单条指定物理总线。</summary>
    Task<ConnectionResult> ConnectBusAsync(Guid busId, CancellationToken cancellationToken = default);

    /// <summary>断开单条指定物理总线。</summary>
    Task DisconnectBusAsync(Guid busId, CancellationToken cancellationToken = default);

    /// <summary>同步已保存的总线与模块，不传模块则不变。</summary>
    void ReloadBuses(IEnumerable<BusDefinition> definitions, IEnumerable<DeviceDefinition>? devices = null);

    /// <summary>与延迟监测轮流使用总线，未监测时传入 null。</summary>
    Task<T> RunExclusiveAsync<T>(Guid busId, Func<IBytePipe?, Task<T>> action, CancellationToken cancellationToken = default);
}
