using System.ComponentModel;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Drivers;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>点位表页，维护每台 PLC 的点位。</summary>
public sealed class PointTablePageViewModel : INotifyPropertyChanged
{
    private readonly TopologyPageViewModel _topology;
    private readonly Func<DriverLibrary> _drivers;
    private readonly PointMonitor _monitor;
    private readonly PointSender _sender;
    private readonly PointCellEditor _cells;
    private IReadOnlyList<PointItem> _selection = [];
    private IReadOnlyList<PlcPoint> _copied = [];
    private Guid _deviceId;
    private bool _readOnly;

    internal PointTablePageViewModel(TopologyPageViewModel topology, ConnectionPageViewModel connections, PointSender sender)
    {
        (_topology, _drivers) = (topology, () => connections.Drivers);
        (_monitor, _sender) = (new PointMonitor(connections), sender);
        _cells = new PointCellEditor(topology, text => Report(text, []));
        topology.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TopologyPageViewModel.IsBusy) or nameof(TopologyPageViewModel.CanSave)) Notify(e.PropertyName);
        };
    }

    public bool HasProject => _topology.HasProject;
    internal PointOwnerChoices? Owners { get; private set; }
    public bool IsBusy => _topology.IsBusy;
    public bool CanSave => _topology.CanSave;
    public string EmptyMessage => HasProject ? "暂无 PLC" : "尚未打开项目";
    public string EmptyAction => HasProject ? "前往连接管理" : "前往拓扑结构";
    public IReadOnlyList<PointDeviceItem> Devices { get; private set; } = [];
    public bool HasDevices => Devices.Count > 0;
    public IReadOnlyList<PointItem> Items { get; private set; } = [];
    public bool HasItems => Items.Count > 0;
    public string EmptyPoints => string.IsNullOrWhiteSpace(Filter) ? "暂无点位" : "没有符合的点位";
    public string? Status { get; private set; }
    public IReadOnlyList<string> Errors { get; private set; } = [];
    public bool HasErrors => Errors.Count > 0;

    /// <summary>缺少驱动时无法判断点位是否有效，不能填写。</summary>
    public bool CanFill => SelectedDevice is { Areas.Count: > 0 };
    public bool CanEdit => CanFill && _selection.Count == 1;
    public bool CanDelete => _selection.Count > 0;
    public bool CanCopy => _selection.Count > 0;
    public bool CanPaste => CanFill && _copied.Count > 0;
    public bool CanRead => CanFill || _monitor.IsRunning;
    public string ReadText => _monitor.IsRunning ? "停止读取" : "读取";
    public bool CanExport => SelectedDevice is not null;
    public string ExportText => SelectedDevice is { Count: > 0 } ? "导出" : "导出模板";
    public string SuggestedFileName => $"{SelectedDevice?.Name}-{(SelectedDevice is { Count: > 0 } ? "点位表" : "点位表模板")}";

    /// <summary>两张表的名称和符合搜索的点位数量。</summary>
    public IReadOnlyList<string> Tables { get; private set; } = [];

    /// <summary>0 为读写表，1 为只读表。</summary>
    public int TableIndex
    {
        get => _readOnly ? 1 : 0;
        set
        {
            if (value == TableIndex || value is not (0 or 1)) return;
            _readOnly = value == 1;
            Notify(nameof(TableIndex), nameof(IsWritable));
            ShowPoints(null);
        }
    }

    public bool IsWritable => !_readOnly;

    public PointDeviceItem? SelectedDevice
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            // 刷新列表时会短暂变为空，不算换了 PLC。
            if (value is not null && value.Device.Id != _deviceId)
            {
                _deviceId = value.Device.Id;
                Filter = "";
                Report(null, []);
            }
            Notify(nameof(SelectedDevice));
            ShowPoints(null);
        }
    }

    public PointItem? SelectedItem
    {
        get;
        set
        {
            field = value;
            Notify(nameof(SelectedItem));
        }
    }

    public string? Filter
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(Filter));
            ShowPoints(Selection.FirstOrDefault());
        }
    } = "";

    /// <summary>当前选中的点位，可以有多个。</summary>
    internal IReadOnlyList<PlcPoint> Selection => [.. _selection.Select(item => item.Point)];

    internal void Select(IReadOnlyList<PointItem> items)
    {
        foreach (var item in _selection) item.IsEditing = false;
        _selection = items;
        if (CanEdit) items[0].IsEditing = true;
        Notify(nameof(CanEdit), nameof(CanDelete), nameof(CanCopy));
    }

    internal void Reload() => Reload(null);

    /// <summary>保存一个点位，没有原点位时新增。</summary>
    /// <param name="before">新增时插在它前面，为空则放到末尾。</param>
    internal void Save(PlcPoint? current, PointRow row, PlcPoint? before = null)
    {
        var (editor, device) = Context();
        var point = PointTable.ParseOne(device.Device.Id, row, device.Areas) with { PointId = current?.PointId ?? Guid.CreateVersion7() };
        if (current is null) editor.AddPoint(point, before);
        else editor.UpdatePoint(current, point);
        Edited(point, null);
    }

    /// <summary>新点位的默认内容，读写方式跟随当前的表。</summary>
    /// <param name="before">插入时的参照点位，为空则接在表的末尾。</param>
    internal PointRow NewRow(PlcPoint? before = null)
    {
        var (_, device) = Context();
        var near = before ?? device.Points.LastOrDefault(InTable) ?? device.Points.LastOrDefault();
        var address = before is null ? PointTable.NextAddress(device.Points, near, device.Areas)
            : PointTable.AddressBefore(device.Points, before, device.Areas);
        var type = near?.Type ?? (PointTable.AreaOf(address, device.Areas) is { IsBit: true } ? PointType.Bit : PointType.Int16);
        return new(0, address, "", PointTable.TextOf(type), _readOnly ? PointTable.ReadOnly : PointTable.ReadWrite, "",
            type == PointType.Bit ? "" : "1");
    }

    internal void DeleteSelected()
    {
        var (editor, device) = Context();
        var removed = _selection.ToHashSet();
        var next = Items.SkipWhile(item => !removed.Contains(item)).FirstOrDefault(item => !removed.Contains(item));
        editor.DeletePoints(device.Device.Id, Selection);
        Edited(next?.Point, null);
    }

    internal void BeginEdit(PointItem item) => _cells.Begin(item);

    /// <summary>列表中填写的内容立即生效，不对或重复时提示。</summary>
    /// <returns>内容可用。</returns>
    internal bool ApplyEdit(PointItem item, PointField field, string? text)
    {
        if (IsBusy || SelectedDevice is not { } device || item.Point.DeviceId != device.Device.Id
            || !_cells.Apply(device, item, field, text)) return false;
        _monitor.Restart();
        return true;
    }

    internal void FinishEdit(PointItem item, PointField field, string? text)
    {
        if (!IsBusy && SelectedDevice is { } device && item.Point.DeviceId == device.Device.Id)
            _cells.Finish(device, item, field, text);
    }

    internal void CancelEdit(PointItem item)
    {
        if (!IsBusy && SelectedDevice is { } device && item.Point.DeviceId == device.Device.Id)
            _cells.Cancel(device, item);
    }

    /// <summary>按列表顺序复制选中的点位。</summary>
    internal void Copy()
    {
        if (!CanCopy) return;
        _copied = [.. Items.Where(_selection.Contains).Select(item => item.Point)];
        Report($"已复制 {_copied.Count} 个点位", []);
        Notify(nameof(CanPaste));
    }

    /// <summary>粘贴到最后一个选中点位的后面，没有选中时放到末尾。</summary>
    /// <returns>新点位所在的行。</returns>
    internal IReadOnlyList<PointItem> Paste()
    {
        if (IsBusy || !CanPaste) return [];
        var (editor, device) = Context();
        var added = PointCopy.Paste(_copied, device.Points, device.Device.Id, device.Areas, canWrite: !_readOnly)
            .Select(point => point.PointId.HasValue ? point : point.Bind(null)).ToList();
        var after = Items.LastOrDefault(_selection.Contains)?.Point;
        var table = device.Points.ToList();
        table.InsertRange(after is null ? table.Count : table.IndexOf(after) + 1, added);
        editor.ReplacePoints(device.Device.Id, table);
        Edited(added[0], added.Count == 1 ? $"已粘贴为 {added[0].Address}“{added[0].Name}”"
            : $"已粘贴 {added.Count} 个点位，{added[0].Address} 至 {added[^1].Address}");
        return [.. Items.Where(item => added.Contains(item.Point))];
    }

    /// <summary>立即下发，不再确认。</summary>
    /// <returns>没有成功的原因，成功时为空。</returns>
    internal async Task<string?> SendAsync(PointItem item, PointPreset command)
    {
        if (IsBusy || !item.CanSend || !item.IsIdle) return null;
        var (_, device) = Context();
        if (item.Point.DeviceId != device.Device.Id) return null;
        item.IsIdle = false;
        try
        {
            var (confirmed, text) = await _sender.SendAsync(device.Device, item.Point, command);
            Report(text, []);
            return confirmed ? null : text;
        }
        finally { item.IsIdle = true; }
    }

    internal void StopReading() => _monitor.Stop();

    /// <summary>开始或停止读取当前显示的点位，停止后不保留旧值。</summary>
    internal async Task ToggleReadingAsync()
    {
        if (_monitor.IsRunning)
        {
            _monitor.Stop();
            return;
        }

        string? reason = null;
        try
        {
            await _monitor.RunAsync(() => SelectedDevice is { } device ? (device.Device, Items) : null, error =>
            {
                Report(error ?? "正在读取", []);
                Notify(nameof(CanRead), nameof(ReadText));
            });
        }
        // 总线断开、切换项目或仿真都会走到这里。
        catch (InvalidOperationException ex) { reason = ex.Message; }
        finally
        {
            foreach (var item in Items) item.Value = null;
            Report(reason, []);
            Notify(nameof(CanRead), nameof(ReadText));
        }
    }

    /// <summary>整表导入，有任何错误都不改动现有点位。</summary>
    internal Task ImportAsync(string path, Func<string?, int, int, string[], Task<bool>> confirm) => _topology.RunExclusiveAsync(async () =>
    {
        // 执行期间锁定整个项目，不会换到另一台 PLC。
        var (editor, device) = Context();
        Report(null, []);
        var drivers = _drivers();
        var (points, errors, model) = await Task.Run(() =>
        {
            var rows = PointTableFile.Read(path);
            var result = PointImport.Check(device.Device, rows, drivers);
            if (result.Errors.Count > 0) return result;
            return result with { Points = PointFunctions.RestoreBindings(result.Points, device.Points, rows.All(row => row.Function is null)) };
        });
        var file = Path.GetFileName(path);
        if (errors.Count > 0)
        {
            Report($"没有导入，{errors.Count} 处有错误" + (model is null ? "" : $"。已按“{model.Name}”检查，改好后再导入"), errors);
            Record(BlackBoxSeverity.Warning, device, $"模块“{device.Name}”没有导入点位表“{file}”，{errors.Count} 处有错误");
            return;
        }

        if (points.Count == 0 && device.Count == 0)
        {
            Report("没有导入，表格中没有点位", []);
            return;
        }

        var lost = PointFunctions.Lost(points, device.Points).Select(point =>
            $"{point.Address} {point.Name} · {Owners?.Describe(point.Owner)} · {PointFunctions.TextOf(point.Function)} · {PointBindings.Label(point.Role)}").ToArray();
        if ((device.Count > 0 || model is not null) && !await confirm(model?.Name, device.Count, points.Count, lost)) return;
        editor.ReplacePoints(device.Device.Id, points);
        if (model is not null) editor.UpdateDevice(device.Device with { Model = model.Id });
        if (points.Count > 0 && !points.Any(InTable)) TableIndex = 1 - TableIndex;
        Edited(null, points.Count == 0 ? "已清空" : $"已导入 {points.Count} 个点位{(model is null ? "" : $"，型号已改为“{model.Name}”")}");
        Record(BlackBoxSeverity.Info, device, $"模块“{device.Name}”从“{file}”导入 {points.Count} 个点位{(model is null ? "" : $"，型号改为“{model.Name}”")}");
    });

    /// <summary>始终导出整张表，不受筛选影响。</summary>
    internal Task ExportAsync(string path) => _topology.RunExclusiveAsync(async () =>
    {
        var (_, device) = Context();
        Report(null, []);
        await Task.Run(() => PointTableFile.Write(path, device.Points, device.Areas));
        Report(device.Count > 0 ? $"已导出 {device.Count} 个点位" : "已导出模板", []);
    });

    private (TopologyEditor Editor, PointDeviceItem Device) Context() =>
        (_topology.Editor ?? throw new InvalidOperationException("尚未打开项目。"),
            SelectedDevice ?? throw new InvalidOperationException("请先选择 PLC。"));

    private void Edited(PlcPoint? select, string? status)
    {
        Report(status, []);
        // 改动的点位要留在眼前，不能被分表或筛选藏起来。
        if (select is not null && !InTable(select)) TableIndex = 1 - TableIndex;
        if (select is not null && !Matches(ItemOf(select))) Filter = "";
        _topology.NotifyEdited();
        Reload(select);
    }

    private void Reload(PlcPoint? select)
    {
        select ??= Selection.FirstOrDefault();
        Owners = _topology.Editor is { } session ? new(session) : null;
        Devices = _topology.Editor is { } editor ? ReadDevices(editor, _drivers()) : [];
        Notify(nameof(HasProject), nameof(CanSave), nameof(Devices), nameof(HasDevices), nameof(EmptyMessage), nameof(EmptyAction));
        SelectedDevice = Devices.FirstOrDefault(item => item.Device.Id == _deviceId) ?? Devices.FirstOrDefault();
        ShowPoints(select);
    }

    // 没有点位区也没有点位的模块不是 PLC。
    private static PointDeviceItem[] ReadDevices(TopologyEditor editor, DriverLibrary drivers)
    {
        var devices = editor.GetDevices().ToLookup(device => device.BusId);
        return [.. editor.GetBuses().SelectMany(bus => devices[bus.Id]
            .OrderBy(device => device.IsExclusive ? 0 : int.TryParse(device.Address, out var addr) ? addr : int.MaxValue)
            .Select(device => new PointDeviceItem(device, bus.Name, drivers.ModelOf(device).Name, editor.GetPoints(device.Id), drivers.AreasOf(device))))
            .Where(item => item.Count > 0 || item.Areas.Count > 0)];
    }

    private void ShowPoints(PlcPoint? select)
    {
        var filter = string.IsNullOrWhiteSpace(Filter) ? null : Filter.Trim();
        PointItem[] found = [.. SelectedDevice?.Points.Select(ItemOf).Where(item => Matches(item, filter)) ?? []];
        Items = [.. found.Where(item => InTable(item.Point))];
        var writable = found.Count(item => item.Point.CanWrite);
        string[] tables = [$"{PointTable.ReadWrite} {writable}", $"{PointTable.ReadOnly} {found.Length - writable}"];
        if (!Tables.SequenceEqual(tables))
        {
            Tables = tables;
            Notify(nameof(Tables));
        }
        _monitor.Restart();
        Notify(nameof(Items), nameof(HasItems), nameof(EmptyPoints), nameof(CanFill), nameof(CanPaste), nameof(CanRead), nameof(CanExport), nameof(ExportText));
        SelectedItem = Items.FirstOrDefault(item => item.Point == select);
        Select(SelectedItem is { } selected ? [selected] : []);
    }

    private PointItem ItemOf(PlcPoint point) => new(point, CanFill, _sender.Allows(point), Owners?.Describe(point.Owner) ?? "");
    private bool InTable(PlcPoint point) => point.CanWrite != _readOnly;
    private bool Matches(PointItem item) => Matches(item, string.IsNullOrWhiteSpace(Filter) ? null : Filter.Trim());
    private static bool Matches(PointItem item, string? filter) => filter is null || item.Contains(filter);

    private void Report(string? status, IReadOnlyList<string> errors)
    {
        (Status, Errors) = (status, errors);
        Notify(nameof(Status), nameof(Errors), nameof(HasErrors));
    }

    private static void Record(BlackBoxSeverity severity, PointDeviceItem device, string summary)
    {
        AppLog.For("项目").Information("{Summary}", summary);
        AppBlackBox.Recorder.Record(BlackBoxCategory.Project, severity, "Project.PointsImported", summary, device.Device.Id, device.Name);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}
