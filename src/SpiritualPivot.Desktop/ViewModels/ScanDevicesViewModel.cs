using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Drivers;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>扫描结果中的一台设备。</summary>
public sealed class ScanItem(ScannedAddress result, bool exists, Action changed)
{
    public ScannedAddress Result => result;
    public string Slot => result.Station is { } station ? $"从站 {station}" : "独占";
    public IReadOnlyList<DeviceModel> Models => result.Models;
    public DeviceModel? Model { get; set; } = result.Models.FirstOrDefault();
    public bool HasChoice => CanSelect && Models.Count > 1;
    public string ModelName => Model?.Name ?? (result.State == ScanState.Garbled ? "应答无效" : "未知设备");
    public bool CanSelect => !exists && Model is not null;
    public string Note => exists ? "已在项目中" : result.State == ScanState.Possible ? "型号待确认" : "";
    public string Elapsed => $"{Math.Max(1, result.Elapsed.TotalMilliseconds):F0} ms";

    // 型号未核实的不默认勾选，由人确认。
    public bool IsSelected
    {
        get;
        set { field = value; changed(); }
    } = !exists && result.State == ScanState.Confirmed;
}

/// <summary>扫描一条总线并挑选要加入的设备。</summary>
public sealed class ScanDevicesViewModel : INotifyPropertyChanged
{
    private readonly ConnectionPageViewModel _page;
    private readonly BusRow _row;
    private CancellationTokenSource? _stop;
    private int _scanned;
    private int _total;
    private string _phase = "";

    internal ScanDevicesViewModel(ConnectionPageViewModel page, BusRow row)
    {
        (_page, _row) = (page, row);
        MaxStation = page.Drivers.Models.Max(model => model.MaxStation) ?? 0;
        To = MaxStation.ToString();
    }

    public int MaxStation { get; }
    public string? From { get; set; } = "1";
    public string? To { get; set; }
    public string? Timeout { get; set; } = "200";
    public ObservableCollection<ScanItem> Items { get; } = [];
    public bool HasItems => Items.Count > 0;
    public bool IsRunning => _stop is not null;
    public bool CanAdd => !IsRunning && Items.Any(item => item is { CanSelect: true, IsSelected: true });
    public string ToggleText => IsRunning ? "停止" : "开始扫描";
    public string Status => IsRunning ? $"正在扫描 {_scanned}/{_total}，{Items.Count} 个应答"
        : _phase.Length == 0 ? "" : $"{_phase}，{(Items.Count == 0 ? "没有设备应答" : $"{Items.Count} 个应答")}";
    public string? Error { get; private set; }
    public bool HasError => Error is not null;

    internal void Stop() => _stop?.Cancel();

    internal async Task StartAsync()
    {
        if (IsRunning) return;
        Items.Clear();
        (_scanned, _phase, Error) = (0, "", null);
        try
        {
            var from = Number(From, "起始从站号", 1, MaxStation);
            var to = Number(To, "结束从站号", from, MaxStation);
            var timeout = Number(Timeout, "等待时间", 20, 5000);
            _total = to - from + 1;
            using var stop = _stop = new CancellationTokenSource();
            Notify();
            await _page.ScanAsync(_row, from, to, TimeSpan.FromMilliseconds(timeout),
                item => Dispatcher.UIThread.Post(() => Apply(item)), stop.Token);
            _phase = "扫描完成";
        }
        catch (OperationCanceledException) { _phase = "已停止"; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
        {
            (_phase, Error) = (_total > 0 && _scanned > 0 ? "扫描中断" : "", ex.Message);
        }
        finally
        {
            _stop = null;
            Notify();
        }
    }

    /// <summary>把勾选的设备加入项目草稿。</summary>
    internal void Add() => _page.AddScanned(_row.Bus.Id, Items.Where(item => item is { CanSelect: true, IsSelected: true })
        .Select(item => (item.Model!, item.Result.Station)).ToArray());

    private void Apply(ScannedAddress result)
    {
        if (result.Station is not null) _scanned++;
        if (result.State != ScanState.Silent)
        {
            var exists = _row.Devices.Any(device => device.Station == result.Station);
            Items.Add(new ScanItem(result, exists, Notify));
        }

        Notify();
    }

    private static int Number(string? text, string label, int min, int max) =>
        int.TryParse(text, out var value) && value >= min && value <= max ? value
            : throw new ArgumentException($"{label}应为 {min} 至 {max} 的整数。");

    private void Notify() => PropertyChanged?.Invoke(this, new(null));
    public event PropertyChangedEventHandler? PropertyChanged;
}
