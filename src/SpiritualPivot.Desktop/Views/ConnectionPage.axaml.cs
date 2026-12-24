using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class ConnectionPage : ContentPage
{
    public event EventHandler? SaveRequested;
    public event EventHandler? NavigateToTopologyRequested;
    public ConnectionPage() => InitializeComponent();
    private MainWindow Owner => (MainWindow)TopLevel.GetTopLevel(this)!;
    private ConnectionPageViewModel ViewModel => (ConnectionPageViewModel)DataContext!;

    private void OnNavigateClick(object? sender, RoutedEventArgs e) => NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);
    private void OnSaveClick(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    // 窗口较窄时上下排列，保证两栏都放得下。
    private void OnPanesSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var stacked = e.NewSize.Width < 860;
        if (stacked == (PaneSplitter.ResizeDirection == GridResizeDirection.Rows)) return;
        Panes.ColumnDefinitions = new ColumnDefinitions(stacked ? "*" : "11*,5,9*");
        Panes.RowDefinitions = new RowDefinitions(stacked ? "*,5,*" : "*");
        PaneSplitter.ResizeDirection = stacked ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        Grid.SetColumn(PaneSplitter, stacked ? 0 : 1);
        Grid.SetRow(PaneSplitter, stacked ? 1 : 0);
        Grid.SetColumn(DevicePane, stacked ? 0 : 2);
        Grid.SetRow(DevicePane, stacked ? 2 : 0);
    }

    private async void OnCreateClick(object? sender, RoutedEventArgs e) => await EditAsync(null);
    private async void OnEditClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is { } row) await EditAsync(row);
    }

    private async Task EditAsync(BusRow? row)
    {
        var owner = Owner;
        var dialog = new BusDialog(row, bus => ViewModel.Apply(bus, row is null));
        if (owner.Screens.ScreenFromWindow(owner) is { } screen)
            dialog.MaxHeight = screen.WorkingArea.Height / screen.Scaling - 64;
        await dialog.ShowDialog(owner);
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is not { Active: false } row) return;
        var owner = Owner;
        var message = row.Devices.Count == 0 ? $"确认删除总线“{row.Name}”？"
            : $"确认删除总线“{row.Name}”？\n\n上面的 {row.Devices.Count} 个模块会一起删除。";
        if (!await ProjectDialog.ConfirmAsync(owner, "删除总线", message + ProjectDialog.LostBindings(ViewModel.CountBindings(row.Bus.Id)), "删除")) return;
        try { ViewModel.Delete(row.Bus.Id); }
        catch (Exception ex) { owner.ProjectError.Show("删除总线失败", ex); }
    }

    private async void OnCreateDeviceClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { CanCreateDevice: true, Selected: { } row }) return;
        if (!CheckDrivers()) return;
        await new DeviceDialog(ViewModel.Drivers.Models, null, row.NextStation, (model, name, station, count) =>
            ViewModel.CreateDevices(row.Bus.Id, model, name, station, count)).ShowDialog(Owner);
    }

    private async void OnScanClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { CanScan: true, Selected: { } row } || !CheckDrivers()) return;
        try { await new ScanDevicesDialog(ViewModel, row).ShowDialog(Owner); }
        catch (Exception ex) { Owner.ProjectError.Show("扫描设备失败", ex); }
    }

    private bool CheckDrivers()
    {
        if (ViewModel.Drivers.Models.Count > 0) return true;
        Owner.ProjectError.Show("没有可用的驱动", "请在“设置”中选择驱动目录。");
        return false;
    }

    private async void OnEditDeviceClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedDevice is not { } item) return;
        await new DeviceDialog(ViewModel.Drivers.Models, item, item.Station, (model, name, station, _) => ViewModel.UpdateDevice(item.Device with
        {
            Model = model.Id, Name = name, Address = model.AddressOf(station)
        })).ShowDialog(Owner);
    }

    private async void OnDeleteDeviceClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedDevice is not { } item) return;
        var owner = Owner;
        if (!await ProjectDialog.ConfirmAsync(owner, "删除模块", $"确认删除模块“{item.Name}”？{ProjectDialog.LostBindings(ViewModel.CountBindings(item.Device.Id))}", "删除")) return;
        try { ViewModel.DeleteDevice(item.Device.Id); }
        catch (Exception ex) { owner.ProjectError.Show("删除模块失败", ex); }
    }

    private async void OnProbeClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { CanProbeDevice: true, SelectedDevice: { } item }) return;
        await new ProbeDialog(item, ViewModel.Drivers.AreasOf(item.Device),
            (area, start, count, token) => ViewModel.ProbeAsync(item, area, start, count, token)).ShowDialog(Owner);
    }

    private async void OnToggleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BusRow row }) return;
        var owner = Owner;
        var manager = ViewModel.Manager;
        try
        {
            var failure = await ViewModel.ToggleAsync(row);
            if (failure is not null && manager == ViewModel.Manager)
                owner.ProjectError.ShowLogged($"总线“{row.Name}”连接失败", failure.Message);
        }
        catch (Exception ex)
        {
            var title = $"总线“{row.Name}”操作失败";
            if (manager == ViewModel.Manager) owner.ProjectError.Show(title, ex);
            else AppLog.Failure("界面", title, ex);
        }
    }
}
