using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class ScanDevicesDialog : Window
{
    public ScanDevicesDialog() => InitializeComponent();

    internal ScanDevicesDialog(ConnectionPageViewModel page, BusRow row) : this()
    {
        DataContext = new ScanDevicesViewModel(page, row);
        Title = $"扫描设备  ·  {row.Name}  ·  {row.Endpoint}";
        // 关闭窗口即停止扫描，总线随之恢复。
        Closed += (_, _) => ViewModel.Stop();
    }

    private ScanDevicesViewModel ViewModel => (ScanDevicesViewModel)DataContext!;

    private async void OnToggleClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.IsRunning) ViewModel.Stop();
        else await ViewModel.StartAsync();
    }

    private void OnAddClick(object? sender, RoutedEventArgs e)
    {
        ViewModel.Add();
        Close();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
