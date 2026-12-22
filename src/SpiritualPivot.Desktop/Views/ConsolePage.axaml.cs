using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class ConsolePage : ContentPage
{
    private bool _openingScan;

    public event EventHandler? NavigateToTopologyRequested;

    public event EventHandler? NavigateToControlGroupsRequested;

    public ConsolePage()
    {
        InitializeComponent();
        // 列表中各组“扫码”按钮的点击冒泡到列表统一处理。
        GroupList.AddHandler(Button.ClickEvent, OnGroupListClick);
    }

    private ConsolePageViewModel? ViewModel => DataContext as ConsolePageViewModel;

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);

    private void OnNavigateControlGroupsClick(object? sender, RoutedEventArgs e) =>
        NavigateToControlGroupsRequested?.Invoke(this, EventArgs.Empty);

    // 先打开或续接会话再弹出扫码窗口，打开失败时直接提示原因；连续点击只处理第一次。
    private async void OnGroupListClick(object? sender, RoutedEventArgs e)
    {
        if (_openingScan || e.Source is not Button { DataContext: ConsoleGroupItemViewModel group } ||
            ViewModel is not { } vm || TopLevel.GetTopLevel(this) is not Window owner)
            return;

        _openingScan = true;
        try
        {
            ScanPageViewModel? scan = null;
            try
            {
                scan = vm.CreateScan();
                await scan.OpenControlGroupAsync(group.GroupId);
            }
            catch (Exception ex)
            {
                scan?.Close();
                await ProjectDialog.ShowErrorAsync(owner, "无法开始扫码", ex);
                return;
            }

            await new ControlGroupScanDialog(scan).ShowDialog(owner);
        }
        finally
        {
            _openingScan = false;
        }
    }
}
