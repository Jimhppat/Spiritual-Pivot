using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class AnalyticsPage : ContentPage
{
    public AnalyticsPage() => InitializeComponent();

    internal AnalyticsPage(AnalyticsPageViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.LoadFailed += error => Owner?.ProjectError.Show("查询产能记录失败", error);
    }

    internal AnalyticsPageViewModel ViewModel => (AnalyticsPageViewModel)DataContext!;
    private MainWindow? Owner => TopLevel.GetTopLevel(this) as MainWindow;

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        (DataContext as AnalyticsPageViewModel)?.Deactivate();
    }

    private void OnTodayClick(object? sender, RoutedEventArgs e) => ViewModel.UsePreset(1);
    private void OnLast7DaysClick(object? sender, RoutedEventArgs e) => ViewModel.UsePreset(7);
    private void OnLast30DaysClick(object? sender, RoutedEventArgs e) => ViewModel.UsePreset(30);
    private void OnRefreshClick(object? sender, RoutedEventArgs e) => ViewModel.Refresh();

    private async void OnExportClick(object? sender, RoutedEventArgs e)
    {
        if (Owner is not { } owner || ViewModel is not { CanExport: true, Report: { } report }) return;
        try
        {
            using var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出产能报表",
                SuggestedFileName = $"产能报表-{report.Filter.FromDate:yyyyMMdd}-{report.Filter.ToDate:yyyyMMdd}",
                DefaultExtension = "xlsx",
                FileTypeChoices =
                [
                    new FilePickerFileType("Excel 工作簿") { Patterns = ["*.xlsx"] },
                    new FilePickerFileType("Excel 表格（CSV）") { Patterns = ["*.csv"] }
                ]
            });
            if (file is null) return;
            if (file.TryGetLocalPath() is { } path) await ViewModel.ExportAsync(report, path);
            else owner.ProjectError.Show("无法导出", "请选择本地文件夹。");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { owner.ProjectError.Show("导出产能报表失败", ex); }
    }
}
