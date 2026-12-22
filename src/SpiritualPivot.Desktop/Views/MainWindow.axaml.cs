using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Communication;
using SpiritualPivot.Desktop.Controls;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly TopologyPageViewModel _topology = new();
    private readonly MonitorPageViewModel _monitor = new();
    private readonly ControlGroupPageViewModel _controlGroups;
    private readonly ChannelBindingPageViewModel _channels;
    private readonly ConnectionPageViewModel _connections;
    private readonly RunModeSwitch _run;
    private ConnectionPage? _connectionPage;
    private readonly ScanPageViewModel _scan = new();
    private readonly ConsolePageViewModel _console;
    private readonly LogPageViewModel _log = new(AppLog.Recent);
    private MonitorPage? _monitorPage;
    private ControlGroupPage? _controlGroupPage;
    private ChannelBindingPage? _channelPage;
    private ScanPage? _scanPage;
    private ConsolePage? _consolePage;
    private LogPage? _logPage;
    private readonly StartupSettings _settings = StartupSettings.ForCurrentUser();
    private bool _confirmingClose;
    private bool _allowClose;

    internal string ProjectDirectory => _settings.ProjectDirectory;

    public MainWindow()
    {
        InitializeComponent();
        _controlGroups = new ControlGroupPageViewModel(_topology);
        _channels = new ChannelBindingPageViewModel(_topology);
        _connections = new ConnectionPageViewModel(_topology, new TransportFactory());
        _run = new RunModeSwitch(_topology, _connections);
        _console = new ConsolePageViewModel(_run);
        ModeSlider.Items = ["实机", "仿真"];
        ModeSlider.SelectedIndex = 0;
        ModeSlider.PropertyChanged += OnModeSliderChanged;
        // 切换页面时拓扑页会离开可视树，显式保留编辑上下文和节点选择。
        Topology.DataContext = _topology;
        DataContext = _topology;
        ShowTopology();
        Opened += OnOpened;

        _topology.ProjectSaved += SyncRuntime;

        // 项目切换后更换运行层，关闭旧扫描会话，并同步刷新监控投影和控制台。
        _topology.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TopologyPageViewModel.Roots))
            {
                _scan.Attach(_topology.Project as TopologyProject, null);
                _monitor.Attach(_topology.Project);
                SyncRuntime();
            }
        };
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        try
        {
            await Topology.OpenProjectAsync(() =>
            {
                _settings.Load();
                return _settings.DefaultProjectPath;
            }, "无法打开默认启动项目");

            // 默认启动项目已包含柜体时直接进入产品监控视图；空项目留在拓扑页便于新建或配置。
            if (_monitor.HasCabinets)
            {
                ShowMonitor();
            }
        }
        catch (Exception ex)
        {
            var title = _settings.DefaultProjectPath is null ? "读取项目设置失败" : "无法打开默认启动项目";
            ProjectError.Show(title, ex);
        }
    }

    // 运行层更换后旧实例立即失效，控制台必须一起换用新的。
    private void SyncRuntime()
    {
        _run.Sync();
        _console.Attach(_topology.Project as TopologyProject);
    }

    // 滑块只提出请求：先退回当前方式，切换成功后才落位，忙碌或失败时不会停在错误的一侧。
    private async void OnModeSliderChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != CabinetCapsuleSlider.SelectedIndexProperty) return;
        var simulating = ModeSlider.SelectedIndex == 1;
        if (simulating == _run.IsSimulating) return;
        ModeSlider.SelectedIndex = _run.IsSimulating ? 1 : 0;
        if (_scan.IsBusy) return;
        try
        {
            await _run.SwitchAsync(simulating);
            ModeSlider.SelectedIndex = _run.IsSimulating ? 1 : 0;
            InfoBar.Classes.Set("simulating", _run.IsSimulating);
            _scan.IsSimulated = _run.IsSimulating;
            _console.Attach(_topology.Project as TopologyProject);
        }
        catch (Exception ex)
        {
            ProjectError.Show("切换实机与仿真失败", ex);
        }
    }

    private void OnDrawerOpened(object? sender, RoutedEventArgs e) => MonitorButton.Focus();

    private void OnDrawerClosed(object? sender, RoutedEventArgs e) => DrawerToggle.Focus();

    // 进入监控前统一处理项目编辑会话中未保存的修改。
    private async void OnMonitorClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        if (!await Topology.CanLeaveProjectAsync(this)) return;

        _monitor.Attach(_topology.Project);
        ShowMonitor();
    }

    private void ShowMonitor()
    {
        if (_monitorPage is null)
        {
            _monitorPage = new MonitorPage { DataContext = _monitor };
            _monitorPage.NavigateToTopologyRequested += (_, _) => ShowTopology();
        }

        MainContent.Content = _monitorPage;
        CurrentPageTitle.Text = "产品监控";
        TopologyStatusText.IsVisible = false;
        SetActiveDrawerButton(MonitorButton);
        MainContent.IsPaneOpen = false;
    }

    private void OnTopologyClick(object? sender, RoutedEventArgs e) => ShowTopology();

    private void ShowTopology()
    {
        MainContent.Content = Topology;
        CurrentPageTitle.Text = "拓扑结构";
        TopologyStatusText.IsVisible = true;
        SetActiveDrawerButton(TopologyButton);
        MainContent.IsPaneOpen = false;
    }

    private void OnChannelClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        if (_channelPage is null)
        {
            _channelPage = new ChannelBindingPage { DataContext = _channels };
            _channelPage.NavigateToTopologyRequested += (_, _) => ShowTopology();
            _channelPage.SaveRequested += async (_, _) =>
            {
                await Topology.TrySaveAsync(this);
                _channels.Reload();
            };
        }
        _channels.Reload();
        MainContent.Content = _channelPage;
        CurrentPageTitle.Text = "通道绑定";
        TopologyStatusText.IsVisible = true;
        SetActiveDrawerButton(ChannelButton);
    }

    private void OnConnectionClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        if (_connectionPage is null)
        {
            _connectionPage = new ConnectionPage { DataContext = _connections };
            _connectionPage.NavigateToTopologyRequested += (_, _) => ShowTopology();
            _connectionPage.SaveRequested += async (_, _) => await Topology.TrySaveAsync(this);
        }
        _connections.Reload();
        MainContent.Content = _connectionPage;
        CurrentPageTitle.Text = "连接管理";
        TopologyStatusText.IsVisible = true;
        SetActiveDrawerButton(ConnectionButton);
    }

    private void OnControlGroupClick(object? sender, RoutedEventArgs e) => ShowControlGroups();

    // 控制分组与拓扑页共用同一编辑会话，两页之间切换不需要先保存；进入时按会话重建节点树。
    private void ShowControlGroups()
    {
        MainContent.IsPaneOpen = false;
        if (_controlGroupPage is null)
        {
            _controlGroupPage = new ControlGroupPage { DataContext = _controlGroups };
            _controlGroupPage.NavigateToTopologyRequested += (_, _) => ShowTopology();
            _controlGroupPage.SaveRequested += async (_, _) =>
            {
                await Topology.TrySaveAsync(this);
                _controlGroups.Reload();
            };
        }

        _controlGroups.Reload();
        MainContent.Content = _controlGroupPage;
        CurrentPageTitle.Text = "控制分组";
        TopologyStatusText.IsVisible = true;
        SetActiveDrawerButton(ControlGroupButton);
    }

    // 扫描基于已保存的拓扑配置，进入前先处理未保存的修改；新建会话的范围取拓扑页当前选中的节点。
    private async void OnScanClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        if (!await Topology.CanLeaveProjectAsync(this)) return;
        _scan.Attach(_topology.Project as TopologyProject, _topology.SelectedNode?.Id);
        MainContent.Content = _scanPage ??= new ScanPage { DataContext = _scan };
        CurrentPageTitle.Text = "条码扫描";
        TopologyStatusText.IsVisible = false;
        SetActiveDrawerButton(ScanButton);
    }

    // 控制台按已保存的配置扫码，进入前先处理未保存的修改，并重新读取控制组。
    private async void OnConsoleClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        if (!await Topology.CanLeaveProjectAsync(this)) return;
        _console.Attach(_topology.Project as TopologyProject);
        if (_consolePage is null)
        {
            _consolePage = new ConsolePage { DataContext = _console };
            _consolePage.NavigateToTopologyRequested += (_, _) => ShowTopology();
            _consolePage.NavigateToControlGroupsRequested += (_, _) => ShowControlGroups();
        }

        MainContent.Content = _consolePage;
        CurrentPageTitle.Text = "控制台";
        TopologyStatusText.IsVisible = false;
        SetActiveDrawerButton(ConsoleButton);
    }

    // 日志不依赖项目，也不影响编辑会话，可随时进入。
    private void OnLogClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        MainContent.Content = _logPage ??= new LogPage { DataContext = _log };
        CurrentPageTitle.Text = "日志";
        TopologyStatusText.IsVisible = false;
        SetActiveDrawerButton(LogButton);
    }

    private void SetActiveDrawerButton(Button active)
    {
        MonitorButton.Classes.Set("current", ReferenceEquals(active, MonitorButton));
        TopologyButton.Classes.Set("current", ReferenceEquals(active, TopologyButton));
        ChannelButton.Classes.Set("current", ReferenceEquals(active, ChannelButton));
        ConnectionButton.Classes.Set("current", ReferenceEquals(active, ConnectionButton));
        ControlGroupButton.Classes.Set("current", ReferenceEquals(active, ControlGroupButton));
        ScanButton.Classes.Set("current", ReferenceEquals(active, ScanButton));
        ConsoleButton.Classes.Set("current", ReferenceEquals(active, ConsoleButton));
        LogButton.Classes.Set("current", ReferenceEquals(active, LogButton));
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
        // 即使没有未保存的草稿，也要先等项目连接和在途操作释放。
        e.Cancel = true;
        _confirmingClose = true;
        try
        {
            await Task.Yield();
            if (!await Topology.CanLeaveProjectAsync(this)) return;
            IsEnabled = false;
            await _connections.DisposeAsync();
            _allowClose = true;
        }
        catch (Exception ex)
        {
            IsEnabled = true;
            ProjectError.Show("释放项目连接失败", ex);
        }
        finally { _confirmingClose = false; }
        if (_allowClose) Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _scan.Close();
        base.OnClosed(e);
    }
}
