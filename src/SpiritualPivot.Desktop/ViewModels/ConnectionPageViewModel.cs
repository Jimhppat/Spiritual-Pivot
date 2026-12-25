using System.ComponentModel;
using Avalonia.Threading;
using Serilog.Events;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Drivers;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

public sealed class ConnectionPageViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly TopologyPageViewModel _topology;
    private readonly ITransportFactory _factory;
    private BusCommunicationService? _service;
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

    /// <summary>当前可用的驱动，打开项目前加载。</summary>
    internal DriverLibrary Drivers { get; private set; } = DriverLibrary.Empty;

    /// <summary>换用新加载的驱动，已打开的总线不断开。</summary>
    internal void UseDrivers(DriverLibrary drivers)
    {
        Drivers = drivers;
        var (severity, summary) = drivers.Failures.Count > 0
            ? (BlackBoxSeverity.Warning, $"已加载 {drivers.Models.Count} 个驱动，{drivers.Failures.Count} 个失败：{string.Join("；", drivers.Failures)}")
            : drivers.Models.Count == 0
                ? (BlackBoxSeverity.Warning, "未加载到任何设备驱动")
                : (BlackBoxSeverity.Info, $"已加载 {drivers.Models.Count} 个驱动：{string.Join("、", drivers.Models.Select(m => m.Name))}");
        AppBlackBox.Recorder.Record(BlackBoxCategory.System, severity, "System.DriversLoaded", summary);
        OnSaved();
    }

    /// <summary>断开总线前等正在进行的动作收尾。</summary>
    internal Func<Task> BeforeDisconnectAsync { get; set; } = () => Task.CompletedTask;

    internal IConnectionManager? Manager => _service?.Connections;

    /// <summary>取得模块的点位读写，不能收发时说明原因。</summary>
    internal IPointAccess PointsFor(DeviceDefinition device)
    {
        if (_service is not { } service) throw new InvalidOperationException("仿真时不连接 PLC，请先切换到实机。");
        return _topology.Project?.GetDevices().Any(item => item with { Name = device.Name } == device) == true ? new PointAccess(service, Drivers)
            : throw new InvalidOperationException("模块有未保存的修改，请先保存项目。");
    }

    /// <summary>实机通讯服务更换时触发，停用时为 null。</summary>
    internal event Action<IBusCommunicationService?>? ServiceChanged;

    /// <summary>草稿里新增、修改或删除后尚未保存的总线。</summary>
    internal IReadOnlyDictionary<Guid, string> GetUnsavedBuses()
    {
        var saved = _topology.Project?.GetBuses() ?? [];
        var draft = _topology.Editor?.GetBuses() ?? [];
        var same = draft.Where(bus => saved.Any(item => item.Id == bus.Id && item.HasSameConnection(bus)))
            .Select(bus => bus.Id).ToHashSet();
        return saved.Concat(draft).Where(bus => !same.Contains(bus.Id))
            .DistinctBy(bus => bus.Id).ToDictionary(bus => bus.Id, bus => bus.Name);
    }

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
            Notify(nameof(Selected), nameof(CanEdit), nameof(CanDelete), nameof(CanCreateDevice), nameof(CanScan), nameof(Devices), nameof(HasDevices));
            SelectedDevice = Devices.FirstOrDefault();
        }
    }

    /// <summary>选中总线上的模块。</summary>
    public IReadOnlyList<DeviceItem> Devices => Selected?.Devices ?? [];
    public bool HasDevices => Devices.Count > 0;
    public bool CanCreateDevice => Selected is { IsExclusive: false };
    public bool CanScan => Selected is { CanProbe: true, IsExclusive: false };
    public bool CanEditDevice => SelectedDevice is not null;
    public bool CanProbeDevice => SelectedDevice is { } item && Drivers.AreasOf(item.Device).Count > 0 && Selected is { CanProbe: true };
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

    /// <summary>启停连接管理器；停用前先释放全部连接。</summary>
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
        var service = _service = new BusCommunicationService(_factory, buses, Drivers.Supported(project.GetDevices()),
            (pipe, device, token) => Drivers.PingAsync(pipe, device, token), blackBox: AppBlackBox.Recorder);
        var manager = service.Connections;
        var logger = _stateLogger = new BusStateLogger(AppLog.For("连接"), buses, AppBlackBox.Recorder);
        _onState = snapshot =>
        {
            logger.OnStateChanged(snapshot);
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(manager, Manager) && !IsBusy) Reload();
            });
        };
        manager.StateChanged += _onState;
        ServiceChanged?.Invoke(service);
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
        if (_service is null) return;
        var buses = _topology.Project!.GetBuses();
        _service.ReloadBuses(buses, Drivers.Supported(_topology.Project.GetDevices()));
        _stateLogger!.Rename(buses);
    }

    internal void Reload(Guid? select = null, Guid? selectDevice = null)
    {
        select ??= Selected?.Bus.Id;
        selectDevice ??= SelectedDevice?.Device.Id;
        var saved = _topology.Project?.GetBuses().ToDictionary(item => item.Id);
        var states = _service?.GetSnapshot().Buses.ToDictionary(item => item.BusId);
        var devices = _topology.Editor?.GetDevices().ToLookup(device => device.BusId, device => new DeviceItem(device, Drivers.ModelOf(device)));
        Buses = _topology.Editor?.GetBuses().Select(bus =>
        {
            var baseline = saved?.GetValueOrDefault(bus.Id);
            var state = baseline is null ? null : states?.GetValueOrDefault(bus.Id);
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
        var changed = editor.GetDevices().Single(item => item.Id == device.Id).Model != device.Model;
        if (changed)
        {
            var areas = Drivers.AreasOf(device);
            if (editor.GetPoints(device.Id).Select(point => PointTable.Misfit(point, areas)).FirstOrDefault(text => text is not null) is { } reason)
                throw new InvalidOperationException($"点位表不适用于新型号：{reason}请先在“点位表”页删除或替换。");
        }
        editor.UpdateDevice(device, changed && !Drivers.ModelOf(device).IsMissing ? Drivers.ModelOf(device).LineCount : null);
        _topology.NotifyEdited();
        Reload(device.BusId, device.Id);
    }

    internal string MappingNotice(params IEnumerable<Guid> devices) =>
        MappingText.OnDelete(_topology.Editor?.GetChannelBindings() ?? [], devices);

    internal void DeleteDevice(Guid id)
    {
        if (IsBusy || _topology.Editor is not { } editor) return;
        editor.DeleteDevice(id);
        _topology.NotifyEdited();
        Reload();
    }

    /// <summary>对模块执行一次只读点位测试。</summary>
    internal async Task<ProbeResult> ProbeAsync(
        DeviceItem item, PointArea area, int start, int count, CancellationToken cancellationToken)
    {
        if (IsBusy || _service is not { } service) throw new InvalidOperationException("总线当前不可用。");
        try
        {
            var result = await service.RunExclusiveAsync(item.Device.BusId, pipe => pipe is null
                ? PointProbe.ReadAsync(Drivers, service.Connections, item.Device, area, start, count, cancellationToken)
                : PointProbe.ReadAsync(Drivers, pipe, item.Device, area, start, count, cancellationToken), cancellationToken);
            // 原始收发字节记入日志供线路排查。
            if (result.Sent.Length > 0)
                AppLog.For("连接").Write(result.Error is null ? LogEventLevel.Information : LogEventLevel.Warning,
                    "模块“{Module}”从站 {Station} 读取 {Point} 起 {Count} 个：{Result}。发送 {Sent}，收到 {Received}，用时 {Elapsed:F0} ms",
                    item.Name, item.Station, area.Name + start, count, result.Error?.TrimEnd('。') ?? string.Join(" ", result.Values),
                    Convert.ToHexString(result.Sent), result.Received.Length == 0 ? "无" : Convert.ToHexString(result.Received),
                    result.Elapsed.TotalMilliseconds);
            var probeSeverity = result.Error is null ? BlackBoxSeverity.Info : BlackBoxSeverity.Warning;
            var probeSummary = result.Error is null
                ? $"读取模块“{item.Name}”从站 {item.Station} {area.Name}{start} 起 {count} 个成功（{Math.Max(1, result.Elapsed.TotalMilliseconds):F0} ms）"
                : $"读取模块“{item.Name}”从站 {item.Station} {area.Name}{start} 起 {count} 个失败：{result.Error.TrimEnd('。')}";
            AppBlackBox.Recorder.Record(BlackBoxCategory.Bus, probeSeverity, "Bus.RegisterProbe", probeSummary, item.Device.Id, item.Name);
            return result;
        }
        finally
        {
            if (service == _service && !IsBusy) Reload();
        }
    }

    /// <summary>扫描总线，每测完一个从站号回报一次。</summary>
    internal async Task ScanAsync(BusRow row, int from, int to, TimeSpan timeout, Action<ScannedAddress> report, CancellationToken token)
    {
        if (IsBusy || _service is not { } service) throw new InvalidOperationException("总线当前不可用。");
        var drivers = Drivers;
        var found = new List<string>();
        var outcome = "未完成";
        var failed = false;
        try
        {
            await service.RunExclusiveAsync(row.Bus.Id, pipe => pipe is null
                ? service.Connections.UseAsync(row.Bus.Id, RunAsync, token) : RunAsync(pipe), token);
            outcome = "完成";
        }
        catch (OperationCanceledException) { outcome = "已停止"; throw; }
        catch { outcome = "失败"; failed = true; throw; }
        finally
        {
            AppLog.For("连接").Information("扫描总线“{Bus}”从站 {From} 至 {To}，{Outcome}，应答 {Count} 个：{Found}",
                row.Name, from, to, outcome, found.Count, found.Count == 0 ? "无" : string.Join("；", found));
            AppBlackBox.Recorder.Record(BlackBoxCategory.Bus, failed ? BlackBoxSeverity.Warning : BlackBoxSeverity.Info,
                "Bus.DeviceScan", $"扫描总线“{row.Name}”从站 {from}–{to} {outcome}，应答 {found.Count} 个", row.Bus.Id, row.Name);
            if (service == _service && !IsBusy) Reload();
        }

        async Task<bool> RunAsync(IBytePipe pipe)
        {
            await foreach (var item in drivers.ScanAsync(pipe, from, to, timeout, row.Devices.Count == 0, token).ConfigureAwait(false))
            {
                if (item.State != ScanState.Silent)
                    found.Add($"{item.Station?.ToString() ?? "独占"} {string.Join("/", item.Models.Select(model => model.Name))} {item.Detail}");
                report(item);
            }

            return true;
        }
    }

    /// <summary>把扫描选中的设备加入草稿，返回加入数量。</summary>
    internal int AddScanned(Guid busId, IEnumerable<(DeviceModel Model, int? Station)> items)
    {
        if (IsBusy || _topology.Editor is not { } editor) return 0;
        var names = editor.GetDevices().Where(device => device.BusId == busId)
            .Select(device => device.Name).ToHashSet(TopologyTree.NameComparer);
        DeviceDefinition? last = null;
        var count = 0;
        foreach (var (model, station) in items)
        {
            var basis = station is { } number ? $"{model.Name}-{number:D2}" : model.Name;
            var name = basis;
            for (var i = 2; !names.Add(name); i++) name = $"{basis} ({i})";
            last = editor.CreateDevices(busId, model, name, station ?? 1)[0];
            count++;
        }

        if (count > 0)
            AppBlackBox.Recorder.Record(BlackBoxCategory.Project, BlackBoxSeverity.Info, "Project.DevicesAdded",
                $"从总线扫描向草稿添加 {count} 台设备", busId);
        _topology.NotifyEdited();
        Reload(busId, last?.Id);
        return count;
    }

    internal async Task<ConnectionFailure?> ToggleAsync(BusRow row)
    {
        if (IsBusy || Manager is not { } manager || !Buses.Contains(row) || !row.CanToggle) return null;
        try
        {
            if (row.Active)
            {
                await BeforeDisconnectAsync();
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
            if (manager == Manager && !IsBusy) Reload();
        }
    }

    private async Task ReleaseAsync()
    {
        if (_service is not { } service) return;
        _closing = true;
        Notify(nameof(IsBusy));
        try
        {
            await BeforeDisconnectAsync();
            await service.DisposeAsync();
            service.Connections.StateChanged -= _onState;
            _service = null;
            ServiceChanged?.Invoke(null);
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
