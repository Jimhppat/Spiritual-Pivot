using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow() => InitializeComponent();

    internal SettingsWindow(StartupSettings settings, string? currentProjectPath) : this() =>
        DataContext = new SettingsViewModel(settings, currentProjectPath);

    private SettingsViewModel ViewModel => (SettingsViewModel)DataContext!;

    private void OnStartupGroupClick(object? sender, RoutedEventArgs e) => SettingsScroll.ScrollToHome();

    private async void OnChooseProjectClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var path = await ProjectDialog.PickProjectAsync(this, "选择默认启动项目");
            if (path is not null) ViewModel.SelectedPath = path;
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(this, "选择项目失败", ex);
        }
    }

    private void OnUseCurrentClick(object? sender, RoutedEventArgs e) =>
        ViewModel.SelectedPath = ViewModel.CurrentProjectPath;

    private void OnClearProjectClick(object? sender, RoutedEventArgs e) => ViewModel.SelectedPath = null;

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnSaveSettingsClick(object? sender, RoutedEventArgs e)
    {
        SettingsLayout.IsEnabled = false;
        try
        {
            await ViewModel.SaveAsync();
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(this, "保存启动设置失败", ex);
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
