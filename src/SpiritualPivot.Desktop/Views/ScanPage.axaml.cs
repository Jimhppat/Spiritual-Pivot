using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class ScanPage : ContentPage
{
    public ScanPage()
    {
        InitializeComponent();
    }

    private ScanPageViewModel? ViewModel => DataContext as ScanPageViewModel;

    private Window? Owner => TopLevel.GetTopLevel(this) as Window;

    private async void OnNewSessionClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || Owner is not { } owner) return;
        try
        {
            await vm.NewSessionAsync();
            ScanInput.Focus();
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(owner, "新建扫描会话失败", ex);
        }
    }

    private async void OnOpenSessionClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || Owner is not { } owner) return;
        try
        {
            using var directory = Directory.Exists(vm.SessionsDirectory)
                ? await owner.StorageProvider.TryGetFolderFromPathAsync(vm.SessionsDirectory) : null;
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "打开扫描会话",
                FileTypeFilter = [new FilePickerFileType("扫描会话") { Patterns = ["*.scan.db"] }],
                SuggestedStartLocation = directory
            });
            if (files.Count == 0) return;
            using var file = files[0];
            var path = file.TryGetLocalPath() ?? throw new IOException("请选择本地扫描会话文件。");
            await vm.OpenSessionAsync(path);
            ScanInput.Focus();
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(owner, "打开扫描会话失败", ex);
        }
    }

    private void OnScanInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || ViewModel is not { } vm) return;
        e.Handled = true;
        vm.Submit();
    }

    private async void OnClearNodeClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedNode: { } node } vm || Owner is not { } owner) return;
        try
        {
            if (!await ProjectDialog.ConfirmAsync(owner, "清空节点条码",
                    $"{node.Path}\n\n将清空该节点已扫描的 {node.ProgressText} 个条码，其他节点不受影响。", "清空"))
                return;

            vm.ClearSelectedNode();
            ScanInput.Focus();
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(owner, "清空节点失败", ex);
        }
    }
}
