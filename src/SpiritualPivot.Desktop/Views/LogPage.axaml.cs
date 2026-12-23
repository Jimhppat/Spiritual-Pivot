using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class LogPage : ContentPage
{
    public LogPage()
    {
        InitializeComponent();
        // 窗口较矮时给列表留出空间，避免详情占满后无法改选其他记录。
        SizeChanged += (_, e) => DetailPanel.MaxHeight = Math.Clamp(e.NewSize.Height * 0.4, 66, 264);
    }

    private LogPageViewModel ViewModel => (LogPageViewModel)DataContext!;

    private void OnFilterClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: LogFilter filter }) ViewModel.Filter = filter;
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is not { } entry || TopLevel.GetTopLevel(this) is not MainWindow { Clipboard: { } clipboard } owner)
            return;
        try { await clipboard.SetTextAsync(entry.FullText); }
        catch (Exception ex) { owner.ProjectError.Show("复制日志失败", ex); }
    }

    private async void OnOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow owner) return;
        try
        {
            var directory = Directory.CreateDirectory(AppLog.DirectoryPath);
            if (!await owner.Launcher.LaunchDirectoryInfoAsync(directory))
                owner.ProjectError.Show("无法打开日志文件夹", directory.FullName);
        }
        catch (Exception ex) { owner.ProjectError.Show("无法打开日志文件夹", ex); }
    }
}
