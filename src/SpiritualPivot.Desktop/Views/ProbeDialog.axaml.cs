using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Drivers;

namespace SpiritualPivot.Desktop.Views;

public partial class ProbeDialog : Window
{
    private readonly CancellationTokenSource _closed = new();
    private readonly Func<PointArea, int, int, CancellationToken, Task<ProbeResult>> _read = null!;
    private readonly IReadOnlyList<PointArea> _areas = [];
    private int _inFlight;
    private bool _isClosed;

    public ProbeDialog() => InitializeComponent();

    internal ProbeDialog(DeviceItem item, IReadOnlyList<PointArea> areas,
        Func<PointArea, int, int, CancellationToken, Task<ProbeResult>> read) : this()
    {
        (_areas, _read) = (areas, read);
        Area.ItemsSource = areas.Select(area => area.Name).ToArray();
        Area.SelectedIndex = 0;
        Title = $"读取测试  ·  {item.Name}  ·  {item.Slot}";
        Opened += (_, _) => Start.Focus();
        // 关闭窗口即停止等待，总线随之释放。
        Closed += (_, _) =>
        {
            _isClosed = true;
            _closed.Cancel();
            if (_inFlight == 0) _closed.Dispose();
        };
    }

    private async void OnReadClick(object? sender, RoutedEventArgs e)
    {
        if (_isClosed) return;
        _inFlight++;
        ReadButton.IsEnabled = false;
        var area = _areas[Area.SelectedIndex];
        Show("读取中…", area, 0, []);
        try
        {
            if (!int.TryParse(Start.Text, out var start)) throw new ArgumentException("起始编号必须为整数。");
            if (!int.TryParse(Count.Text, out var count)) throw new ArgumentException("数量必须为整数。");
            var result = await _read(area, start, count, _closed.Token);
            Show(result.Error ?? $"已应答，用时 {result.Elapsed.TotalMilliseconds:F0} ms", area, start, result.Values);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch (Exception ex) { Show(ex.Message, area, 0, []); }
        finally
        {
            _inFlight--;
            if (_isClosed && _inFlight == 0) _closed.Dispose();
            else ReadButton.IsEnabled = true;
        }
    }

    // 字按有符号 16 位数显示，另附十六进制原值。
    private void Show(string status, PointArea area, int start, IReadOnlyList<ushort> values)
    {
        Status.Text = status;
        Status.IsVisible = true;
        Values.ItemsSource = values.Select((value, i) => $"{area.Name + (start + i * area.Step),-7}" +
            (area.IsBit ? value == 0 ? "OFF" : "ON" : $"{(short)value,8}   0x{value:X4}")).ToArray();
        ValuesBox.IsVisible = values.Count > 0;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
