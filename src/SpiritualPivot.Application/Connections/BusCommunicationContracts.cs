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
    ConnectionFailure? Failure);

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

    /// <summary>并发连接所有尚未连接的配置总线。</summary>
    Task<CommunicationBatchResult> ConnectAllAsync(CancellationToken cancellationToken = default);

    /// <summary>取消在途连接并并发断开全部总线。</summary>
    Task<CommunicationBatchResult> DisconnectAllAsync(CancellationToken cancellationToken = default);

    /// <summary>连接单条指定物理总线。</summary>
    Task<ConnectionResult> ConnectBusAsync(Guid busId, CancellationToken cancellationToken = default);

    /// <summary>断开单条指定物理总线。</summary>
    Task DisconnectBusAsync(Guid busId, CancellationToken cancellationToken = default);

    /// <summary>同步已保存的最新物理总线配置。</summary>
    void ReloadBuses(IEnumerable<BusDefinition> definitions);
}
