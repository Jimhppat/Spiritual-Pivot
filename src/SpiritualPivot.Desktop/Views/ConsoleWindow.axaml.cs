using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

/// <summary>控制台独立窗体，显示一个柜体的控制组。</summary>
public partial class ConsoleWindow : Window
{
    private readonly ConsoleViewModel? _console;
    private ScanPageViewModel? _scan;
    private ControlGroupScanDialog? _scanDialog;

    public ConsoleWindow() => InitializeComponent();

    internal ConsoleWindow(ConsoleViewModel console) : this()
    {
        DataContext = _console = console;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => console.Refresh();
        console.Attached += OnAttached;
        Opened += (_, _) => timer.Start();
        Closed += (_, _) =>
        {
            timer.Stop();
            console.Attached -= OnAttached;
            CancelScan();
            console.ShowCabinet(null);
        };
    }

    public event EventHandler? NavigateToControlGroupsRequested;

    /// <summary>扫码结束，条码可能已变化。</summary>
    public event EventHandler? ScanFinished;

    internal bool IsScanning => _scan is not null;

    // 换项目或模式后，原来的扫码不能继续。
    private void OnAttached(bool switched)
    {
        if (switched) CancelScan();
        if (_console is { HasCabinet: false }) Close();
    }

    private void OnNavigateControlGroupsClick(object? sender, RoutedEventArgs e) =>
        NavigateToControlGroupsRequested?.Invoke(this, EventArgs.Empty);

    private async void OnChooseRecipeClick(object? sender, RoutedEventArgs e)
    {
        if (_console is not { } console || ItemOf(sender) is not ConsoleGroupItemViewModel group) return;
        try
        {
            console.ReloadRecipes();
            await new ConsoleRecipeDialog(group.Name, console.Recipes, group.Recipe?.FilePath,
                filePath => console.ChooseRecipe(group.GroupId, filePath)).ShowDialog(this);
        }
        catch (Exception ex) { await ShowErrorAsync("无法选择配方", ex); }
    }

    private async void OnStartClick(object? sender, RoutedEventArgs e) =>
        await RunAsync(sender, "启动失败", item => item.StartAsync());

    private async void OnStopClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "停止失败", async item =>
    {
        // 确认期间状态可能已变，以确认前的操作为准。
        if (item.StopConfirmation is not { } message) return await item.StopAsync();
        if (!await ProjectDialog.ConfirmAsync(this, $"结束{item.Name}", message, "结束")) return null;
        return item.StopConfirmation is null ? "运行状态已变化，本次没有结束，请查看当前状态。" : await item.StopAsync();
    });

    private async Task RunAsync(object? sender, string failure, Func<ConsoleItemViewModel, Task<string?>> action)
    {
        if (ItemOf(sender) is not { } item) return;
        string title = $"{item.Name}{failure}";
        try
        {
            if (await action(item) is { } error) await ShowErrorAsync(title, new InvalidOperationException(error));
        }
        catch (Exception ex) { await ShowErrorAsync(title, ex); }
    }

    private async void OnScanClick(object? sender, RoutedEventArgs e)
    {
        if (IsScanning || _console is not { } console ||
            ItemOf(sender) is not ConsoleGroupItemViewModel { CanScan: true } group) return;

        ScanPageViewModel? scan = null;
        try
        {
            _scan = scan = console.CreateScan();
            await scan.OpenControlGroupAsync(group.GroupId);
            // 读取期间已取消，不再弹窗。
            if (_scan != scan) return;
            _scanDialog = new ControlGroupScanDialog(scan);
            await _scanDialog.ShowDialog(this);
            if (scan.HasChanges) console.ResetAfterScan(group.GroupId);
        }
        catch (Exception ex) { await ShowErrorAsync("无法开始扫码", ex); }
        finally
        {
            if (_scan == scan) CancelScan();
            ScanFinished?.Invoke(this, EventArgs.Empty);
        }
    }

    private void CancelScan()
    {
        var (scan, dialog) = (_scan, _scanDialog);
        (_scan, _scanDialog) = (null, null);
        dialog?.Close();
        scan?.Close();
    }

    // 窗体已关闭时只记日志，不再弹窗。
    private async Task ShowErrorAsync(string title, Exception error)
    {
        if (IsVisible) await ProjectDialog.ShowErrorAsync(this, title, error);
        else AppLog.Failure("界面", title, error);
    }

    private static ConsoleItemViewModel? ItemOf(object? sender) => (sender as Control)?.DataContext as ConsoleItemViewModel;
}
