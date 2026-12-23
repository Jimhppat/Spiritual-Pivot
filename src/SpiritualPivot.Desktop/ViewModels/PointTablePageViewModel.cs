using System.ComponentModel;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Drivers;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>点位表页左侧的一台 PLC。</summary>
public sealed class PointDeviceItem(DeviceDefinition device, string busName, string modelName, IReadOnlyList<PlcPoint> points, IReadOnlyList<PointArea> areas)
{
    public DeviceDefinition Device => device;
    public string Name => device.Name;
    public string Place => $"{busName}  ·  {(device.IsExclusive ? "独占" : $"从站 {device.Address}")}  ·  {modelName}";
    public int Count => points.Count;
    internal IReadOnlyList<PlcPoint> Points => points;

    /// <summary>可用的点位区，缺少驱动时为空。</summary>
    internal IReadOnlyList<PointArea> Areas => areas;
}

/// <summary>点位列表中的一行。</summary>
public sealed class PointItem(PlcPoint point)
{
    internal PlcPoint Point => point;
    public string Address => point.Address;
    public string Name => point.Name;
    public string Type => PointTable.TextOf(point.Type);
    public string Note => point.Note;
    internal bool Contains(string text) =>
        new[] { Address, Name, Note }.Any(value => value.Contains(text, StringComparison.OrdinalIgnoreCase));
}

/// <summary>点位表页，维护每台 PLC 的点位。</summary>
public sealed class PointTablePageViewModel : INotifyPropertyChanged
{
    private readonly TopologyPageViewModel _topology;
    private readonly Func<DriverLibrary> _drivers;
    private IReadOnlyList<PlcPoint> _selection = [];
    private Guid _deviceId;
    private bool _readOnly;

    internal PointTablePageViewModel(TopologyPageViewModel topology, Func<DriverLibrary> drivers)
    {
        (_topology, _drivers) = (topology, drivers);
        topology.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TopologyPageViewModel.IsBusy) or nameof(TopologyPageViewModel.CanSave)) Notify(e.PropertyName);
        };
    }

    public bool HasProject => _topology.HasProject;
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
            Notify(nameof(TableIndex));
            ShowPoints(null);
        }
    }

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
            ShowPoints(_selection.FirstOrDefault());
        }
    } = "";

    /// <summary>当前选中的点位，可以有多个。</summary>
    internal IReadOnlyList<PlcPoint> Selection
    {
        get => _selection;
        set
        {
            _selection = value;
            Notify(nameof(CanEdit), nameof(CanDelete));
        }
    }

    internal void Reload() => Reload(null);

    /// <summary>保存一个点位，没有原点位时新增。</summary>
    /// <param name="before">新增时插在它前面，为空则放到末尾。</param>
    internal void Save(PlcPoint? current, PointRow row, PlcPoint? before = null)
    {
        var (editor, device) = Context();
        var point = PointTable.ParseOne(device.Device.Id, row, device.Areas);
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
        return new(0, address, "", PointTable.TextOf(type), _readOnly ? PointTable.ReadOnly : PointTable.ReadWrite, "");
    }

    internal void DeleteSelected()
    {
        var (editor, device) = Context();
        var next = Items.Select(item => item.Point).SkipWhile(point => !_selection.Contains(point))
            .FirstOrDefault(point => !_selection.Contains(point));
        editor.DeletePoints(device.Device.Id, _selection);
        Edited(next, null);
    }

    /// <summary>整表导入，有任何错误都不改动现有点位。</summary>
    /// <param name="confirm">已有点位时，用现有和新的数量询问是否替换。</param>
    internal Task ImportAsync(string path, Func<int, int, Task<bool>> confirm) => _topology.RunExclusiveAsync(async () =>
    {
        // 执行期间锁定整个项目，不会换到另一台 PLC。
        var (editor, device) = Context();
        Report(null, []);
        var (points, errors) = await Task.Run(() => PointTable.Parse(device.Device.Id, PointTableFile.Read(path), device.Areas));
        var file = Path.GetFileName(path);
        if (errors.Count > 0)
        {
            Report($"没有导入，{errors.Count} 行有错误", errors);
            Record(BlackBoxSeverity.Warning, device, $"模块“{device.Name}”没有导入点位表“{file}”，{errors.Count} 行有错误");
            return;
        }

        if (points.Count == 0 && device.Count == 0)
        {
            Report("没有导入，表格中没有点位", []);
            return;
        }

        if (device.Count > 0 && !await confirm(device.Count, points.Count)) return;
        editor.ReplacePoints(device.Device.Id, points);
        if (points.Count > 0 && !points.Any(InTable)) TableIndex = 1 - TableIndex;
        Edited(null, points.Count == 0 ? "已清空" : $"已导入 {points.Count} 个点位");
        Record(BlackBoxSeverity.Info, device, $"模块“{device.Name}”从“{file}”导入 {points.Count} 个点位");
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
        if (select is not null && !Matches(new PointItem(select))) Filter = "";
        _topology.NotifyEdited();
        Reload(select);
    }

    private void Reload(PlcPoint? select)
    {
        select ??= _selection.FirstOrDefault();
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
            .OrderBy(device => device.IsExclusive ? 0 : int.Parse(device.Address))
            .Select(device => new PointDeviceItem(device, bus.Name, drivers.ModelOf(device).Name, editor.GetPoints(device.Id), drivers.AreasOf(device))))
            .Where(item => item.Count > 0 || item.Areas.Count > 0)];
    }

    private void ShowPoints(PlcPoint? select)
    {
        PointItem[] found = [.. SelectedDevice?.Points.Select(point => new PointItem(point)).Where(Matches) ?? []];
        Items = [.. found.Where(item => InTable(item.Point))];
        var writable = found.Count(item => item.Point.CanWrite);
        string[] tables = [$"{PointTable.ReadWrite} {writable}", $"{PointTable.ReadOnly} {found.Length - writable}"];
        if (!Tables.SequenceEqual(tables))
        {
            Tables = tables;
            Notify(nameof(Tables));
        }
        Notify(nameof(Items), nameof(HasItems), nameof(EmptyPoints), nameof(CanFill), nameof(CanExport), nameof(ExportText));
        SelectedItem = Items.FirstOrDefault(item => item.Point == select);
        Selection = SelectedItem is { } selected ? [selected.Point] : [];
    }

    private bool InTable(PlcPoint point) => point.CanWrite != _readOnly;
    private bool Matches(PointItem item) => string.IsNullOrWhiteSpace(Filter) || item.Contains(Filter.Trim());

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
