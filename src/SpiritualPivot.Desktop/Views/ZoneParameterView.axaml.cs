using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class ZoneParameterView : UserControl
{
    public event EventHandler? NavigateToZonesRequested;

    public ZoneParameterView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => ViewModel?.SetVisible(true);
        DetachedFromVisualTree += (_, _) => ViewModel?.SetVisible(false);
    }

    private ZoneParameterViewModel? ViewModel => DataContext as ZoneParameterViewModel;

    private void OnNavigateZonesClick(object? sender, RoutedEventArgs e) =>
        NavigateToZonesRequested?.Invoke(this, EventArgs.Empty);

    private void OnValueClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PointItem { CanSend: true } item } button)
            PointSendFlyout.Show(button, item.Point, command => Send(item, command));
    }

    private async void Send(PointItem item, PointPreset command)
    {
        if (ViewModel is not { } vm || TopLevel.GetTopLevel(this) is not MainWindow owner) return;
        try
        {
            if (await vm.SendAsync(item, command) is { } reason) owner.ProjectError.ShowLogged("下发没有成功", reason);
        }
        catch (Exception ex) { owner.ProjectError.Show("下发失败", ex); }
    }
}
