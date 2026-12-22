using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class ConsolePage : ContentPage
{
    public event EventHandler? NavigateToTopologyRequested;

    public event EventHandler? NavigateToControlGroupsRequested;

    public ConsolePage()
    {
        InitializeComponent();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => ViewModel?.Refresh();
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) => timer.Stop();
    }

    private ConsolePageViewModel? ViewModel => DataContext as ConsolePageViewModel;

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);

    private void OnNavigateControlGroupsClick(object? sender, RoutedEventArgs e) =>
        NavigateToControlGroupsRequested?.Invoke(this, EventArgs.Empty);

    private void OnStartClick(object? sender, RoutedEventArgs e) => ViewModel?.SelectedGroup?.Start();

    private void OnStopClick(object? sender, RoutedEventArgs e) => ViewModel?.SelectedGroup?.Stop();

    private async void OnScanClick(object? sender, RoutedEventArgs e)
    {
        if (!Workspace.IsEnabled || ViewModel is not { SelectedGroup: { CanScan: true } group } vm ||
            TopLevel.GetTopLevel(this) is not Window owner)
            return;

        // 打开或续接会话期间锁定选组，离开页面后不再弹出旧组的扫码窗口。
        Workspace.IsEnabled = false;
        ScanPageViewModel? scan = null;
        try
        {
            scan = vm.CreateScan();
            await scan.OpenControlGroupAsync(group.GroupId);
            if (TopLevel.GetTopLevel(this) != owner || vm.SelectedGroup != group)
            {
                scan.Close();
                return;
            }

            await new ControlGroupScanDialog(scan).ShowDialog(owner);
        }
        catch (Exception ex)
        {
            scan?.Close();
            if (TopLevel.GetTopLevel(this) == owner)
                await ProjectDialog.ShowErrorAsync(owner, "无法开始扫码", ex);
            else
                AppLog.Failure("界面", "无法开始扫码", ex);
        }
        finally
        {
            Workspace.IsEnabled = true;
        }
    }
}
