using System.Diagnostics;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;

namespace SpiritualPivot.Application.Connections;

/// <summary>项目物理总线一键连接与断开后端服务。</summary>
public sealed class BusCommunicationService : IBusCommunicationService
{
    private static readonly TimeSpan DefaultPingInterval = TimeSpan.FromSeconds(2);
    private readonly ConnectionManager _manager;
    private readonly BusLatencyMonitor? _latency;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, BusSnapshot> _notified = [];
    private readonly Queue<CommunicationSnapshot> _notifications = [];
    private BusDefinition[] _buses;
    private CancellationTokenSource? _connectCts;
    private Task<CommunicationBatchResult>? _connectingTask;
    private Task<CommunicationBatchResult>? _disconnectingTask;
    private Task _publisher = Task.CompletedTask;
    private bool _publishing;
    private bool _disposed;

    /// <summary>传入 ping 时，对已打开的总线持续测延迟。</summary>
    public BusCommunicationService(ITransportFactory factory, IEnumerable<BusDefinition> definitions,
        IEnumerable<DeviceDefinition>? devices = null, DevicePing? ping = null, TimeSpan? pingInterval = null,
        IBlackBoxRecorder? blackBox = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(definitions);

        _buses = definitions.ToArray();
        _manager = new ConnectionManager(factory, _buses);
        foreach (var bus in _buses) _notified[bus.Id] = _manager.GetSnapshot(bus.Id);
        if (ping is not null)
        {
            _latency = new BusLatencyMonitor(_manager, ping, pingInterval ?? DefaultPingInterval, PublishLatest, blackBox);
            _latency.SetDevices(devices ?? []);
        }

        _manager.StateChanged += OnBusStateChanged;
    }

    public BusCommunicationService(ITransportFactory factory, ITopologyProject project,
        DevicePing? ping = null, IBlackBoxRecorder? blackBox = null)
        : this(factory, (project ?? throw new ArgumentNullException(nameof(project))).GetBuses(),
            project.GetDevices(), ping, null, blackBox)
    {
    }

    /// <summary>供上层驱动复用的底层连接管理器。</summary>
    public IConnectionManager Connections => _manager;

    public event Action<CommunicationSnapshot>? StateChanged;

    public CommunicationSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            var statuses = new BusStatus[_buses.Length];
            for (var i = 0; i < _buses.Length; i++)
            {
                var bus = _buses[i];
                statuses[i] = ToStatus(bus, _manager.GetSnapshot(bus.Id));
            }

            return new CommunicationSnapshot(ComputeOverallState(statuses), Array.AsReadOnly(statuses));
        }
    }

    public void ReloadBuses(IEnumerable<BusDefinition> definitions, IEnumerable<DeviceDefinition>? devices = null)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var next = definitions.ToArray();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _manager.ApplyDefinitions(next);
            _buses = next;
            var nextIds = next.Select(static b => b.Id).ToHashSet();
            foreach (var removed in _notified.Keys.Where(id => !nextIds.Contains(id)).ToArray())
                _notified.Remove(removed);
            foreach (var bus in next) _notified[bus.Id] = _manager.GetSnapshot(bus.Id);
            if (devices is not null) _latency?.SetDevices(devices);
            EnqueuePublishLocked(BuildSnapshotFromNotifiedLocked());
        }
    }

    public Task<T> RunExclusiveAsync<T>(
        Guid busId, Func<IBytePipe?, Task<T>> action, CancellationToken cancellationToken = default)
    {
        lock (_gate) ObjectDisposedException.ThrowIf(_disposed, this);
        return _latency is null ? action(null) : _latency.RunExclusiveAsync(busId, action, cancellationToken);
    }

    public Task<CommunicationBatchResult> ConnectAllAsync(
        IReadOnlySet<Guid>? except = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<CommunicationBatchResult>? pendingDisconnect;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connectingTask is { IsCompleted: false } running)
                return running.WaitAsync(cancellationToken);
            pendingDisconnect = _disconnectingTask is { IsCompleted: false } d ? d : null;
        }

        return StartConnectAllAsync(pendingDisconnect, except, cancellationToken);
    }

    public Task<CommunicationBatchResult> DisconnectAllAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<CommunicationBatchResult> disconnecting;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_disconnectingTask is { IsCompleted: false } running)
                return running.WaitAsync(cancellationToken);

            _connectCts?.Cancel();
            var buses = _buses;
            disconnecting = _disconnectingTask = DisconnectBatchCoreAsync(buses);
        }

        return disconnecting.WaitAsync(cancellationToken);
    }

    public Task<ConnectionResult> ConnectBusAsync(Guid busId, CancellationToken cancellationToken = default)
    {
        lock (_gate) ObjectDisposedException.ThrowIf(_disposed, this);
        return _manager.TryConnectAsync(busId, cancellationToken);
    }

    public Task DisconnectBusAsync(Guid busId, CancellationToken cancellationToken = default)
    {
        lock (_gate) ObjectDisposedException.ThrowIf(_disposed, this);
        return _manager.DisconnectAsync(busId, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        Task? pendingConnect;
        Task? pendingDisconnect;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _connectCts?.Cancel();
            pendingConnect = _connectingTask;
            pendingDisconnect = _disconnectingTask;
        }

        try { await _manager.DisposeAsync().ConfigureAwait(false); }
        catch
        {
            // 释放未完成时保持可用，允许重试。
            lock (_gate) _disposed = false;
            throw;
        }

        _manager.StateChanged -= OnBusStateChanged;
        if (pendingConnect is not null)
            await pendingConnect.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (pendingDisconnect is not null)
            await pendingDisconnect.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (_latency is not null) await _latency.WaitForExitAsync().ConfigureAwait(false);
        Task publisher;
        lock (_gate) publisher = _publisher;
        await publisher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task<CommunicationBatchResult> StartConnectAllAsync(
        Task<CommunicationBatchResult>? pendingDisconnect, IReadOnlySet<Guid>? except, CancellationToken cancellationToken)
    {
        if (pendingDisconnect is not null)
            await pendingDisconnect.WaitAsync(cancellationToken).ConfigureAwait(false);

        Task<CommunicationBatchResult> running;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connectingTask is { IsCompleted: false } existing)
            {
                running = existing;
            }
            else
            {
                var batchCts = _connectCts = new CancellationTokenSource();
                var buses = except is null ? _buses : [.. _buses.Where(bus => !except.Contains(bus.Id))];
                running = _connectingTask = ConnectBatchCoreAsync(buses, batchCts);
            }
        }

        return await running.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<CommunicationBatchResult> ConnectBatchCoreAsync(
        BusDefinition[] buses, CancellationTokenSource batchCts)
    {
        try
        {
            if (buses.Length == 0) return new CommunicationBatchResult([]);

            var tasks = buses.Select(bus => ConnectSingleSafeAsync(bus, batchCts.Token)).ToArray();
            var outcomes = await Task.WhenAll(tasks).ConfigureAwait(false);
            return new CommunicationBatchResult(Array.AsReadOnly(outcomes));
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_connectCts, batchCts)) _connectCts = null;
            }

            batchCts.Dispose();
        }
    }

    private async Task<BusActionOutcome> ConnectSingleSafeAsync(BusDefinition bus, CancellationToken token)
    {
        try
        {
            var result = await _manager.TryConnectAsync(bus.Id, token).ConfigureAwait(false);
            return new BusActionOutcome(bus.Id, bus.Name, result.Success, result.Failure, result.Failure?.Message);
        }
        catch (OperationCanceledException)
        {
            return new BusActionOutcome(bus.Id, bus.Name, Succeeded: false, ErrorMessage: "连接已取消。", Canceled: true);
        }
        catch (Exception ex)
        {
            Trace.TraceError("[SpiritualPivot] 连接总线“{0}”失败：{1}", bus.Name, ex);
            return new BusActionOutcome(bus.Id, bus.Name, Succeeded: false, ErrorMessage: ex.Message);
        }
    }

    private async Task<CommunicationBatchResult> DisconnectBatchCoreAsync(BusDefinition[] buses)
    {
        if (buses.Length == 0) return new CommunicationBatchResult([]);
        var tasks = buses.Select(DisconnectSingleSafeAsync).ToArray();
        var outcomes = await Task.WhenAll(tasks).ConfigureAwait(false);
        return new CommunicationBatchResult(Array.AsReadOnly(outcomes));
    }

    private async Task<BusActionOutcome> DisconnectSingleSafeAsync(BusDefinition bus)
    {
        try
        {
            await _manager.DisconnectAsync(bus.Id).ConfigureAwait(false);
            return new BusActionOutcome(bus.Id, bus.Name, Succeeded: true);
        }
        catch (Exception ex)
        {
            Trace.TraceError("[SpiritualPivot] 断开总线“{0}”失败：{1}", bus.Name, ex);
            return new BusActionOutcome(bus.Id, bus.Name, Succeeded: false, ErrorMessage: ex.Message);
        }
    }

    private void OnBusStateChanged(BusSnapshot changed)
    {
        lock (_gate)
        {
            if (!_notified.ContainsKey(changed.BusId)) return;
            _notified[changed.BusId] = changed;
            if (changed.State == BusState.Connected) _latency?.TryStart(changed.BusId);
            EnqueuePublishLocked(BuildSnapshotFromNotifiedLocked());
        }
    }

    private void PublishLatest()
    {
        lock (_gate) EnqueuePublishLocked(BuildSnapshotFromNotifiedLocked());
    }

    private void EnqueuePublishLocked(CommunicationSnapshot snapshot)
    {
        if (StateChanged is null) return;
        _notifications.Enqueue(snapshot);
        if (_publishing) return;
        _publishing = true;
        _publisher = Task.Run(PublishLoop);
    }

    private void PublishLoop()
    {
        while (true)
        {
            CommunicationSnapshot next;
            lock (_gate)
            {
                if (_notifications.Count == 0) { _publishing = false; return; }
                next = _notifications.Dequeue();
            }

            if (StateChanged is not { } handlers) continue;
            foreach (var handler in Delegate.EnumerateInvocationList(handlers))
            {
                try { handler(next); }
                catch (Exception ex) { Trace.TraceError("[SpiritualPivot] 通讯聚合状态通知失败：{0}", ex); }
            }
        }
    }

    private CommunicationSnapshot BuildSnapshotFromNotifiedLocked()
    {
        var statuses = new BusStatus[_buses.Length];
        for (var i = 0; i < _buses.Length; i++)
        {
            var bus = _buses[i];
            statuses[i] = ToStatus(bus, _notified[bus.Id]);
        }

        return new CommunicationSnapshot(ComputeOverallState(statuses), Array.AsReadOnly(statuses));
    }

    private BusStatus ToStatus(BusDefinition bus, BusSnapshot snap) => new(
        bus.Id,
        bus.Name,
        bus.Endpoint is SerialEndpoint ? "串口" : "TCP",
        FormatEndpoint(bus.Endpoint),
        snap.State,
        snap.IsAcquired && _latency?.Holds(bus.Id) != true,
        snap.ReleasePending,
        snap.LastError,
        snap.Failure,
        snap.State == BusState.Connected ? _latency?.Get(bus.Id) : null);

    private static string FormatEndpoint(BusEndpoint endpoint) => endpoint switch
    {
        SerialEndpoint s => $"{s.PortName} · {s.BaudRate} {s.DataBits}{s.Parity.ToString()[0]}{s.StopBits}",
        TcpClientEndpoint t => t.Address.Contains(':') ? $"[{t.Address}]:{t.Port}" : $"{t.Address}:{t.Port}",
        _ => endpoint.ToString() ?? string.Empty
    };

    private static CommunicationState ComputeOverallState(BusStatus[] statuses)
    {
        if (statuses.Length == 0) return CommunicationState.NoBuses;
        if (statuses.Any(static s => s.State == BusState.Disconnecting || s.ReleasePending))
            return CommunicationState.Disconnecting;
        if (statuses.Any(static s => s.State == BusState.Connecting))
            return CommunicationState.Connecting;

        var connected = statuses.Count(static s => s.State == BusState.Connected);
        if (connected == statuses.Length) return CommunicationState.Connected;
        if (connected > 0) return CommunicationState.PartiallyConnected;
        return statuses.Any(static s => s.State == BusState.Faulted)
            ? CommunicationState.Faulted
            : CommunicationState.Disconnected;
    }
}
