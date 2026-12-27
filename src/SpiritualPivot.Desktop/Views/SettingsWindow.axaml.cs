using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SpiritualPivot.Application.Auth;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class SettingsWindow : Window
{
    private readonly UserManagementViewModel? _users;

    public SettingsWindow() => InitializeComponent();

    internal SettingsWindow(StartupSettings settings, string? currentProjectPath, AuthSession? auth = null) : this()
    {
        DataContext = new SettingsViewModel(settings, currentProjectPath);
        AccountGroup.IsVisible = auth is not null;
        if (auth is not null)
        {
            _users = new UserManagementViewModel(auth);
            UserManagement.DataContext = _users;
            UserManagement.ErrorToast = ProjectError;
        }
    }

    private SettingsViewModel ViewModel => (SettingsViewModel)DataContext!;

    private void OnProjectGroupClick(object? sender, RoutedEventArgs e)
    {
        ProjectError.Dismiss();
        ProjectGroup.Classes.Set("active", true);
        AccountGroup.Classes.Set("active", false);
        ProjectPanel.IsVisible = true;
        AccountPanel.IsVisible = false;
        SettingsScroll.ScrollToHome();
    }

    private void OnAccountGroupClick(object? sender, RoutedEventArgs e)
    {
        if (_users is null) return;
        ProjectError.Dismiss();
        _users.Reload();
        ProjectGroup.Classes.Set("active", false);
        AccountGroup.Classes.Set("active", true);
        ProjectPanel.IsVisible = false;
        AccountPanel.IsVisible = true;
    }

    private async void OnChooseDirectoryClick(object? sender, RoutedEventArgs e) =>
        await PickFolderAsync("选择项目存储文件夹", ViewModel.ProjectDirectory, SelectDirectory);

    private async void OnChooseDriversClick(object? sender, RoutedEventArgs e) =>
        await PickFolderAsync("选择驱动目录", ViewModel.DriverDirectory, SelectDrivers);

    private async void OnChooseRecipesClick(object? sender, RoutedEventArgs e) =>
        await PickFolderAsync("选择配方目录", ViewModel.RecipeDirectory, SelectRecipes);

    private async Task PickFolderAsync(string title, string current, Action<string> apply)
    {
        try
        {
            using var start = await StorageProvider.TryGetFolderFromPathAsync(current);
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title,
                SuggestedStartLocation = start,
                AllowMultiple = false
            });
            if (folders.Count == 0) return;
            using var folder = folders[0];
            if (folder.TryGetLocalPath() is { } path) apply(Path.TrimEndingDirectorySeparator(path));
            else ProjectError.Show("无法使用该文件夹", "请选择本地文件夹。");
        }
        catch (Exception ex)
        {
            ProjectError.Show("选择文件夹失败", ex);
        }
    }

    private void SelectDrivers(string directory)
    {
        ProjectError.Dismiss();
        ViewModel.DriverDirectory = directory;
    }

    private void OnResetDriversClick(object? sender, RoutedEventArgs e) =>
        SelectDrivers(StartupSettings.DefaultDriverDirectory);

    private void SelectRecipes(string directory)
    {
        ProjectError.Dismiss();
        ViewModel.RecipeDirectory = directory;
    }

    private void OnResetRecipesClick(object? sender, RoutedEventArgs e) =>
        SelectRecipes(StartupSettings.DefaultRecipeDirectory);

    private void OnResetDebounceClick(object? sender, RoutedEventArgs e)
    {
        ProjectError.Dismiss();
        ViewModel.ResetDebounce();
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
            ProjectError.Show("选择项目失败", ex);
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
            ProjectError.Show("保存项目设置失败", ex);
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
