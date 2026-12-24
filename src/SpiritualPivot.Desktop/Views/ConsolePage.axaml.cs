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
        AttachedToVisualTree += (_, _) =>
        {
            timer.Start();
            ViewModel?.SetVisible(true);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            ViewModel?.SetVisible(false);
        };
    }

    private ConsolePageViewModel? ViewModel => DataContext as ConsolePageViewModel;

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);

    private void OnNavigateControlGroupsClick(object? sender, RoutedEventArgs e) =>
        NavigateToControlGroupsRequested?.Invoke(this, EventArgs.Empty);

    private async void OnStartClick(object? sender, RoutedEventArgs e) => await RunAsync("启动失败", item => item.StartAsync());

    private async void OnStopClick(object? sender, RoutedEventArgs e) => await RunAsync("停止失败", item => item.StopAsync());

    private async Task RunAsync(string failure, Func<ConsoleItemViewModel, Task<string?>> action)
    {
        if (ViewModel?.SelectedItem is not { } item) return;
        string title = $"{item.Name}{failure}";
        try
        {
            if (await action(item) is { } error) await ShowErrorAsync(title, new InvalidOperationException(error));
        }
        catch (Exception ex) { await ShowErrorAsync(title, ex); }
    }

    // 已离开控制台时只记日志，不再弹窗。
    private async Task ShowErrorAsync(string title, Exception error)
    {
        if (TopLevel.GetTopLevel(this) is Window owner) await ProjectDialog.ShowErrorAsync(owner, title, error);
        else AppLog.Failure("界面", title, error);
    }

    private async void OnScanClick(object? sender, RoutedEventArgs e)
    {
        if (!Workspace.IsEnabled || ViewModel is not { SelectedItem: ConsoleGroupItemViewModel { CanScan: true } group } vm ||
            TopLevel.GetTopLevel(this) is not Window owner)
            return;

        // 会话加载期间锁定选组，防离页后误弹窗。
        Workspace.IsEnabled = false;
        ScanPageViewModel? scan = null;
        try
        {
            scan = vm.CreateScan();
            await scan.OpenControlGroupAsync(group.GroupId);
            if (TopLevel.GetTopLevel(this) != owner || vm.SelectedItem != group)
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
