using Avalonia.Controls;
using Avalonia.Interactivity;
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
        if (!await ProjectDialog.ConfirmAsync(owner, "删除总线", $"确认删除总线“{row.Name}”？", "删除")) return;
        try { ViewModel.Delete(row.Bus.Id); }
        catch (Exception ex) { owner.ProjectError.Show("删除总线失败", ex); }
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
