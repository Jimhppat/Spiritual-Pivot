using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class BlackBoxPage : ContentPage
{
    public BlackBoxPage()
    {
        InitializeComponent();
        // 窗口较矮时给列表留出空间，避免详情占满。
        SizeChanged += (_, e) => DetailPanel.MaxHeight = Math.Clamp(e.NewSize.Height * 0.4, 66, 264);
    }

    internal BlackBoxPage(BlackBoxPageViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.SearchFailed += error => Owner?.ProjectError.Show("查询黑匣子历史失败", error);
    }

    private BlackBoxPageViewModel ViewModel => (BlackBoxPageViewModel)DataContext!;
    private MainWindow? Owner => TopLevel.GetTopLevel(this) as MainWindow;

    private void OnCurrentClick(object? sender, RoutedEventArgs e) => ViewModel.IsHistory = false;
    private void OnHistoryClick(object? sender, RoutedEventArgs e) => ViewModel.IsHistory = true;

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is not { } row || Owner is not { Clipboard: { } clipboard } owner) return;
        try { await clipboard.SetTextAsync(row.Detail); }
        catch (Exception ex) { owner.ProjectError.Show("复制记录失败", ex); }
    }

    private async void OnExportClick(object? sender, RoutedEventArgs e) =>
        await ExportAsync("黑匣子", ViewModel.ExportRowsAsync);

    private async void OnExportAroundClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is { } row) await ExportAsync("黑匣子-前后记录", path => ViewModel.ExportAroundAsync(row, path));
    }

    private async Task ExportAsync(string name, Func<string, Task<int>> export)
    {
        if (Owner is not { } owner) return;
        try
        {
            using var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出黑匣子记录",
                SuggestedFileName = $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}",
                DefaultExtension = "csv",
                FileTypeChoices =
                [
                    new FilePickerFileType("Excel 表格（CSV）") { Patterns = ["*.csv"] },
                    new FilePickerFileType("JSON") { Patterns = ["*.json"] }
                ]
            });
            if (file is null) return;
            if (file.TryGetLocalPath() is { } path) await export(path);
            else owner.ProjectError.Show("无法导出", "请选择本地文件夹。");
        }
        catch (Exception ex) { owner.ProjectError.Show("导出黑匣子记录失败", ex); }
    }
}
