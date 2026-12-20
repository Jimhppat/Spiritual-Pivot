using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly TopologyPageViewModel _topology = new();
    private bool _confirmingClose;
    private bool _allowClose;

    private static readonly string ProjectDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify),
        "Spiritual Pivot", "Projects");

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _topology;
    }

    private void OnDrawerOpened(object? sender, RoutedEventArgs e) => TopologyButton.Focus();

    private void OnDrawerClosed(object? sender, RoutedEventArgs e) => DrawerToggle.Focus();

    private void OnTopologyClick(object? sender, RoutedEventArgs e) => ShowTopology();

    private void ShowTopology()
    {
        MainContent.Content ??= new TopologyPage();
        TopologyButton.Classes.Set("current", true);
        MainContent.IsPaneOpen = false;
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        await new SettingsWindow().ShowDialog(this);
    }

    private async void OnNewProjectClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        var name = await ProjectDialog.GetProjectNameAsync(this, ProjectDirectory);
        if (name is not null)
            await SwitchProjectAsync(() => TopologyProject.Create(ProjectDirectory, name));
    }

    private async void OnOpenProjectClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        try
        {
            using var directory = Directory.Exists(ProjectDirectory)
                ? await StorageProvider.TryGetFolderFromPathAsync(ProjectDirectory) : null;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "打开项目",
                FileTypeFilter = [new FilePickerFileType("项目数据库") { Patterns = ["*.db"] }],
                SuggestedStartLocation = directory
            });
            if (files.Count == 0) return;
            using var file = files[0];
            var path = file.TryGetLocalPath() ?? throw new IOException("请选择本地项目数据库文件。");
            await SwitchProjectAsync(() => TopologyProject.Open(path));
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(this, "打开项目失败", ex);
        }
    }

    private async Task SwitchProjectAsync(Func<ITopologyProject> open)
    {
        if (!await CanLeaveProjectAsync()) return;
        try
        {
            await _topology.LoadAsync(open);
            ShowTopology();
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(this, "无法载入项目", ex);
        }
    }

    private async void OnSaveProjectClick(object? sender, RoutedEventArgs e) => await TrySaveAsync();

    private async Task<bool> TrySaveAsync()
    {
        MainContent.IsPaneOpen = false;
        try
        {
            if (_topology.HasPendingCount &&
                !await _topology.ApplyAsync(message => ProjectDialog.ConfirmReductionAsync(this, message)))
                return false;

            await _topology.SaveAsync();
            return !_topology.HasUnsavedChanges;
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(this, "保存项目失败", ex);
            return false;
        }
    }

    private async Task<bool> CanLeaveProjectAsync()
    {
        if (!_topology.HasUnsavedChanges) return true;
        var choice = await ProjectDialog.AskToSaveAsync(this, _topology.ProjectName);
        return choice == ProjectDialog.Choice.Discard ||
               choice == ProjectDialog.Choice.Accept && await TrySaveAsync();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _allowClose) return;
        if (_confirmingClose || _topology.IsBusy)
        {
            e.Cancel = true;
            return;
        }
        if (!_topology.HasUnsavedChanges) return;

        // 首次关闭先取消，等待用户决策和可能的磁盘写入，再放行一次关闭。
        e.Cancel = true;
        _confirmingClose = true;
        _allowClose = await CanLeaveProjectAsync();
        _confirmingClose = false;
        if (_allowClose) Close();
    }
}
