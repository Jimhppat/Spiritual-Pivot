using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class ControlGroupScanDialog : Window
{
    public ControlGroupScanDialog() => InitializeComponent();

    internal ControlGroupScanDialog(ScanPageViewModel scan) : this()
    {
        DataContext = scan;
        Opened += (_, _) => ScanInput.Focus();
        // 每扫一枪都已落盘，关闭窗口只释放会话文件；下次打开同一控制组时续扫。
        Closed += (_, _) => scan.Close();
    }

    private ScanPageViewModel? ViewModel => DataContext as ScanPageViewModel;

    private void OnScanInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || ViewModel is not { } vm) return;
        e.Handled = true;
        vm.Submit();
    }

    private async void OnClearNodeClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedNode: { } node } vm) return;
        try
        {
            if (!await ProjectDialog.ConfirmAsync(this, "清空节点条码",
                    $"{node.Path}\n\n将清空该节点已扫描的 {node.ProgressText} 个条码，其他节点不受影响。", "清空"))
                return;

            vm.ClearSelectedNode();
            ScanInput.Focus();
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(this, "清空节点失败", ex);
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
