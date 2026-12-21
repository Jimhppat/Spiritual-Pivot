using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly TopologyPageViewModel _topology = new();
    private readonly ScanPageViewModel _scan = new();
    private ScanPage? _scanPage;
    private readonly StartupSettings _settings = StartupSettings.ForCurrentUser();
    private bool _confirmingClose;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _topology;
        Opened += OnOpened;
        // 拓扑页切换项目后关闭旧项目的扫描会话文件。
        _topology.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TopologyPageViewModel.Roots))
                _scan.Attach(_topology.Project as TopologyProject, null);
        };
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        try
        {
            await _topology.LoadAsync(() =>
            {
                _settings.Load();
                return _settings.DefaultProjectPath is { } path ? TopologyProject.Open(path) : null;
            });
        }
        catch (Exception ex)
        {
            var title = _settings.DefaultProjectPath is null ? "读取启动设置失败" : "无法打开默认启动项目";
            await ProjectDialog.ShowErrorAsync(this, title, ex);
        }
    }

    private void OnDrawerOpened(object? sender, RoutedEventArgs e) => TopologyButton.Focus();

    private void OnDrawerClosed(object? sender, RoutedEventArgs e) => DrawerToggle.Focus();

    private void OnTopologyClick(object? sender, RoutedEventArgs e) => ShowTopology();

    private void ShowTopology()
    {
        MainContent.Content = Topology;
        TopologyButton.Classes.Set("current", true);
        ScanButton.Classes.Set("current", false);
        MainContent.IsPaneOpen = false;
    }

    // 扫描基于已保存的拓扑配置，进入前先处理未保存的修改；新建会话的范围取拓扑页当前选中的节点。
    private async void OnScanClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        if (!await Topology.CanLeaveProjectAsync()) return;
        _scan.Attach(_topology.Project as TopologyProject, _topology.SelectedNode?.Id);
        MainContent.Content = _scanPage ??= new ScanPage { DataContext = _scan };
        TopologyButton.Classes.Set("current", false);
        ScanButton.Classes.Set("current", true);
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        var currentPath = (_topology.Project as TopologyProject)?.DatabaseFilePath;
        var settings = new SettingsWindow(_settings, currentPath);
        if (Screens.ScreenFromWindow(this) is { } screen)
        {
            var area = screen.WorkingArea.Size.ToSize(screen.Scaling);
            settings.Width = Math.Min(settings.Width, area.Width - 48);
            settings.Height = Math.Min(settings.Height, area.Height - 80);
        }
        await settings.ShowDialog(this);
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _allowClose) return;
        if (_confirmingClose || _topology.IsBusy || _scan.IsBusy)
        {
            e.Cancel = true;
            return;
        }
        if (!_topology.HasUnsavedChanges) return;

        // 首次关闭先取消，等待用户决策和可能的磁盘写入，再放行一次关闭。
        e.Cancel = true;
        _confirmingClose = true;
        _allowClose = await Topology.CanLeaveProjectAsync();
        _confirmingClose = false;
        if (_allowClose) Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _scan.Close();
        base.OnClosed(e);
    }
}
