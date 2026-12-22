using System.ComponentModel;
using Avalonia.Threading;
using Serilog.Events;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Drivers;

namespace SpiritualPivot.Desktop.ViewModels;

public sealed class ConnectionPageViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly TopologyPageViewModel _topology;
    private readonly ITransportFactory _factory;
    private ConnectionManager? _manager;
    private Action<BusSnapshot>? _onState;
    private BusStateLogger? _stateLogger;
    private bool _closing;
    private bool _enabled = true;

    internal ConnectionPageViewModel(TopologyPageViewModel topology, ITransportFactory factory)
    {
        _topology = topology;
        _factory = factory;
        topology.BeforeProjectChangeAsync = ChangeProjectAsync;
        topology.ProjectSaved += OnSaved;
        topology.PropertyChanged += OnTopologyChanged;
    }

    internal IConnectionManager? Manager => _manager;
    public bool HasProject => _topology.HasProject;
    public bool IsBusy => _topology.IsBusy || _closing;
    public bool CanSave => _topology.CanSave;
    public bool HasBuses => Buses.Count > 0;
    public bool CanEdit => Selected is not null;
    public bool CanDelete => Selected is { Active: false };
    public IReadOnlyList<BusRow> Buses { get; private set; } = [];
    public BusRow? Selected
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            Notify(nameof(Selected), nameof(CanEdit), nameof(CanDelete), nameof(CanCreateDevice), nameof(Devices), nameof(HasDevices));
            SelectedDevice = Devices.FirstOrDefault();
        }
    }

    /// <summary>选中总线上的模块。</summary>
    public IReadOnlyList<DeviceItem> Devices => Selected?.Devices ?? [];
    public bool HasDevices => Devices.Count > 0;
    public bool CanCreateDevice => Selected is { IsExclusive: false };
    public bool CanEditDevice => SelectedDevice is not null;
    public bool CanProbeDevice => SelectedDevice is { IsExclusive: false } && Selected is { CanProbe: true };
    public DeviceItem? SelectedDevice
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            Notify(nameof(SelectedDevice), nameof(CanEditDevice), nameof(CanProbeDevice));
        }
    }

    /// <summary>停用时先释放全部连接，之后打开项目也不建立，仿真因此碰不到硬件。重新启用后不自动连接。</summary>
    internal async Task SetEnabledAsync(bool enabled)
    {
        if (!enabled) await ReleaseAsync();
        else if (!_enabled && _topology.Project is { } project) Open(project);
        _enabled = enabled;
    }

    private async Task ChangeProjectAsync(ITopologyProject next)
    {
        await ReleaseAsync();
        if (_enabled) Open(next);
    }

    private void Open(ITopologyProject project)
    {
        var buses = project.GetBuses();
        var manager = _manager = new ConnectionManager(_factory, buses);
        var logger = _stateLogger = new BusStateLogger(AppLog.For("连接"), buses);
        _onState = snapshot =>
        {
            logger.OnStateChanged(snapshot);
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(manager, _manager) && !IsBusy) Reload();
            });
        };
        manager.StateChanged += _onState;
    }

    private void OnTopologyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(TopologyPageViewModel.IsBusy))
        {
            Notify(nameof(IsBusy));
            if (!IsBusy) Reload();
        }
        if (args.PropertyName == nameof(TopologyPageViewModel.CanSave)) Notify(nameof(CanSave));
    }

    private void OnSaved()
    {
        if (_manager is null) return;
        var buses = _topology.Project!.GetBuses();
        _manager.ApplyDefinitions(buses);
        _stateLogger!.Rename(buses);
    }

    internal void Reload(Guid? select = null, Guid? selectDevice = null)
    {
        select ??= Selected?.Bus.Id;
        selectDevice ??= SelectedDevice?.Device.Id;
        var saved = _topology.Project?.GetBuses().ToDictionary(item => item.Id);
        var devices = _topology.Editor?.GetDevices().ToLookup(device => device.BusId, device => new DeviceItem(device));
        Buses = _topology.Editor?.GetBuses().Select(bus =>
        {
            var baseline = saved?.GetValueOrDefault(bus.Id);
            var state = baseline is null ? null : _manager?.GetSnapshot(bus.Id);
            return new BusRow(bus, baseline, state, [.. devices![bus.Id].OrderBy(item => item.Station)]);
        }).ToArray() ?? [];
        Notify(nameof(HasProject), nameof(HasBuses), nameof(Buses));
        Selected = Buses.FirstOrDefault(item => item.Bus.Id == select) ?? Buses.FirstOrDefault();
        SelectedDevice = Devices.FirstOrDefault(item => item.Device.Id == selectDevice) ?? Devices.FirstOrDefault();
    }

    internal void Apply(BusDefinition bus, bool create)
    {
        if (IsBusy || _topology.Editor is not { } editor) return;
        if (create) bus = editor.CreateBus(bus.Name, bus.Endpoint, bus.Timeouts);
        else
        {
            var current = Buses.Single(row => row.Bus.Id == bus.Id);
            if (current.Active && !current.Bus.HasSameConnection(bus))
                throw new InvalidOperationException("请先断开总线再修改连接参数。");
            editor.UpdateBus(bus);
        }
        _topology.NotifyEdited();
        Reload(bus.Id);
    }

    internal void Delete(Guid id)
    {
        if (IsBusy || _topology.Editor is not { } editor) return;
        if (Buses.Single(row => row.Bus.Id == id).Active) throw new InvalidOperationException("请先断开总线。");
        editor.DeleteBus(id);
        _topology.NotifyEdited();
        Reload();
    }

    internal void CreateDevices(Guid busId, DeviceModel model, string name, int station, int count)
    {
        if (IsBusy || _topology.Editor is not { } editor) return;
        var created = editor.CreateDevices(busId, model, name, station, count);
        _topology.NotifyEdited();
        Reload(busId, created[0].Id);
    }

    internal void UpdateDevice(DeviceDefinition device)
    {
        if (IsBusy || _topology.Editor is not { } editor) return;
        editor.UpdateDevice(device);
        _topology.NotifyEdited();
        Reload(device.BusId, device.Id);
    }

    internal void DeleteDevice(Guid id)
    {
        if (IsBusy || _topology.Editor is not { } editor) return;
        editor.DeleteDevice(id);
        _topology.NotifyEdited();
        Reload();
    }

    /// <summary>向模块读一次寄存器，只读不写。期间独占总线，结束后恢复原来的连接状态。</summary>
    internal async Task<ProbeResult> ProbeAsync(DeviceItem item, int start, int count, CancellationToken cancellationToken)
    {
        if (IsBusy || _manager is not { } manager) throw new InvalidOperationException("总线当前不可用。");
        try
        {
            var result = await RegisterProbe.ReadAsync(manager, item.Device, start, count, cancellationToken);
            // 总线打不开已由 BusStateLogger 记录。原始字节只写日志，供排查线路。
            if (result.Sent.Length > 0)
                AppLog.For("连接").Write(result.Error is null ? LogEventLevel.Information : LogEventLevel.Warning,
                    "模块“{Module}”从站 {Station} 读取 D{Start} 起 {Count} 个：{Result}。发送 {Sent}，收到 {Received}，用时 {Elapsed:F0} ms",
                    item.Name, item.Station, start, count, result.Error?.TrimEnd('。') ?? string.Join(" ", result.Values),
                    Convert.ToHexString(result.Sent), result.Received.Length == 0 ? "无" : Convert.ToHexString(result.Received),
                    result.Elapsed.TotalMilliseconds);
            return result;
        }
        finally
        {
            if (manager == _manager && !IsBusy) Reload();
        }
    }

    internal async Task<ConnectionFailure?> ToggleAsync(BusRow row)
    {
        if (IsBusy || _manager is not { } manager || !Buses.Contains(row) || !row.CanToggle) return null;
        try
        {
            if (row.Active)
            {
                await manager.DisconnectAsync(row.Bus.Id);
                return null;
            }
            var operation = manager.TryConnectAsync(row.Bus.Id);
            Reload(row.Bus.Id);
            return (await operation).Failure;
        }
        catch (OperationCanceledException) when (!row.Active)
        {
            // 正在打开时请求断开或切换项目，状态由管理器的最终快照更新。
            return null;
        }
        finally
        {
            if (manager == _manager && !IsBusy) Reload();
        }
    }

    private async Task ReleaseAsync()
    {
        if (_manager is null) return;
        _closing = true;
        Notify(nameof(IsBusy));
        try
        {
            await _manager.DisposeAsync();
            _manager.StateChanged -= _onState;
            _manager = null;
            _onState = null;
            _stateLogger = null;
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException("总线释放超时，请稍后重试。", ex);
        }
        finally
        {
            _closing = false;
            Notify(nameof(IsBusy));
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ReleaseAsync();
        _topology.BeforeProjectChangeAsync = null;
        _topology.ProjectSaved -= OnSaved;
        _topology.PropertyChanged -= OnTopologyChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var property in properties) PropertyChanged?.Invoke(this, new(property));
    }
}

/// <summary>总线上的一个模块。</summary>
public sealed class DeviceItem(DeviceDefinition device)
{
    public DeviceDefinition Device => device;
    public DeviceModel Model { get; } = DeviceModel.All.Single(model => model.Id == device.Model);
    public string Name => device.Name;
    public bool IsExclusive => Model.MaxStation is null;
    public int Station => IsExclusive ? 0 : int.Parse(device.Address);
    public string Slot => IsExclusive ? "独占" : $"从站 {device.Address}";
}

public sealed class BusRow(BusDefinition bus, BusDefinition? saved, BusSnapshot? snapshot, IReadOnlyList<DeviceItem> devices)
{
    public IReadOnlyList<DeviceItem> Devices => devices;
    public bool IsExclusive => devices.Any(item => item.IsExclusive);
    /// <summary>最小的空闲从站号。</summary>
    public int NextStation => Enumerable.Range(1, devices.Count + 1).First(number => devices.All(item => item.Station != number));
    public string Summary => $"{Endpoint}  ·  模块 {devices.Count}";
    public BusDefinition Bus => bus;
    public string Name => bus.Name;
    public string Kind => bus.Endpoint is SerialEndpoint ? "串口" : "TCP";
    public string Endpoint => bus.Endpoint switch
    {
        SerialEndpoint serial => $"{serial.PortName}  ·  {serial.BaudRate}  {serial.DataBits}{serial.Parity.ToString()[0]}{serial.StopBits}",
        TcpClientEndpoint tcp => tcp.Address.Contains(':') ? $"[{tcp.Address}]:{tcp.Port}" : $"{tcp.Address}:{tcp.Port}",
        _ => throw new InvalidOperationException("未知的总线类型。")
    };
    public bool Active => snapshot is { State: BusState.Connecting or BusState.Connected or BusState.Disconnecting }
        or { ReleasePending: true };
    public bool CanToggle => saved is not null && saved.HasSameConnection(bus) && snapshot is { State: not BusState.Disconnecting };
    /// <summary>可以做读取测试：参数已保存，并且没有正在打开、关闭或被占用。</summary>
    public bool CanProbe => CanToggle && snapshot is { State: not BusState.Connecting, IsAcquired: false, ReleasePending: false };
    public string Action => snapshot?.State == BusState.Connecting ? "取消连接" : Active ? "断开" : "连接";
    public string? Error => snapshot?.LastError;
    public bool HasError => !string.IsNullOrEmpty(Error);
    public string Status => snapshot?.State switch
    {
        BusState.Connecting => "连接中",
        BusState.Connected when snapshot.IsAcquired => "使用中",
        BusState.Connected => bus.Endpoint is SerialEndpoint ? "串口已打开" : "TCP 已连接",
        BusState.Disconnecting => "断开中",
        BusState.Faulted => snapshot.ReleasePending ? "释放未完成" : "连接故障",
        // 已保存的总线只有在停用期间才没有快照。
        _ => saved != bus ? "待保存" : snapshot is null ? "仿真时停用" : "未连接"
    };
}
