using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Drivers;

namespace SpiritualPivot.Desktop.Views;

public partial class ProbeDialog : Window
{
    private readonly CancellationTokenSource _closed = new();
    private readonly Func<int, int, CancellationToken, Task<ProbeResult>> _read = null!;

    public ProbeDialog() => InitializeComponent();

    internal ProbeDialog(DeviceItem item, Func<int, int, CancellationToken, Task<ProbeResult>> read) : this()
    {
        _read = read;
        Title = $"读取测试  ·  {item.Name}  ·  {item.Slot}";
        Opened += (_, _) => Start.Focus();
        // 关闭窗口即停止等待，总线随之释放。
        Closed += (_, _) => _closed.Cancel();
    }

    private async void OnReadClick(object? sender, RoutedEventArgs e)
    {
        ReadButton.IsEnabled = false;
        Show("读取中…", 0, []);
        try
        {
            if (!int.TryParse(Start.Text, out var start)) throw new ArgumentException("起始寄存器必须为整数。");
            if (!int.TryParse(Count.Text, out var count)) throw new ArgumentException("数量必须为整数。");
            var result = await _read(start, count, _closed.Token);
            Show(result.Error ?? $"已应答，用时 {result.Elapsed.TotalMilliseconds:F0} ms", start, result.Values);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { Show(ex.Message, 0, []); }
        finally { ReadButton.IsEnabled = true; }
    }

    // 十进制按有符号 16 位数显示，另附十六进制原值。
    private void Show(string status, int start, IReadOnlyList<ushort> values)
    {
        Status.Text = status;
        Status.IsVisible = true;
        Values.ItemsSource = values.Select((value, i) => $"{$"D{start + i}",-7}{(short)value,8}   0x{value:X4}").ToArray();
        ValuesBox.IsVisible = values.Count > 0;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
