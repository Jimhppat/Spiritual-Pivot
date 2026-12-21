using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow() => InitializeComponent();

    internal SettingsWindow(StartupSettings settings, string? currentProjectPath) : this() =>
        DataContext = new SettingsViewModel(settings, currentProjectPath);

    private SettingsViewModel ViewModel => (SettingsViewModel)DataContext!;

    private void OnProjectGroupClick(object? sender, RoutedEventArgs e) => SettingsScroll.ScrollToHome();

    private async void OnChooseDirectoryClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            using var start = await StorageProvider.TryGetFolderFromPathAsync(ViewModel.ProjectDirectory);
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择项目存储文件夹",
                SuggestedStartLocation = start,
                AllowMultiple = false
            });
            if (folders.Count == 0) return;
            using var folder = folders[0];
            if (folder.TryGetLocalPath() is not { } path)
            {
                ProjectError.Show("无法设置项目存储路径", "请选择本地文件夹。");
                return;
            }
            SelectDirectory(Path.TrimEndingDirectorySeparator(path));
        }
        catch (Exception ex)
        {
            ProjectError.Show("选择文件夹失败", ex.Message);
        }
    }

    private void SelectDirectory(string directory)
    {
        ProjectError.Dismiss();
        ViewModel.ProjectDirectory = directory;
    }

    private void OnResetDirectoryClick(object? sender, RoutedEventArgs e) =>
        SelectDirectory(StartupSettings.DefaultProjectDirectory);

    private async void OnChooseProjectClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var path = await ProjectDialog.PickProjectAsync(this, "选择默认打开项目", ViewModel.ProjectDirectory);
            if (path is not null) SelectProject(path);
        }
        catch (Exception ex)
        {
            ProjectError.Show("选择项目失败", ex.Message);
        }
    }

    private void SelectProject(string? path)
    {
        ProjectError.Dismiss();
        ViewModel.SelectedPath = path;
    }

    private void OnUseCurrentClick(object? sender, RoutedEventArgs e) => SelectProject(ViewModel.CurrentProjectPath);

    private void OnClearProjectClick(object? sender, RoutedEventArgs e) => SelectProject(null);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnSaveSettingsClick(object? sender, RoutedEventArgs e)
    {
        SettingsLayout.IsEnabled = false;
        try
        {
            if (await ViewModel.SaveAsync() is { } error)
            {
                ProjectError.Show(error.Title, error.Message);
                return;
            }
        }
        catch (Exception ex)
        {
            ProjectError.Show("保存项目设置失败", ex.Message);
            return;
        }
        finally
        {
            SettingsLayout.IsEnabled = true;
        }
        Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!SettingsLayout.IsEnabled) e.Cancel = true;
    }
}
