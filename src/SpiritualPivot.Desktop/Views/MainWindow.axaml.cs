using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Communication;
using SpiritualPivot.Desktop.Controls;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Drivers;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly TopologyPageViewModel _topology = new();
    private readonly MonitorPageViewModel _monitor = new();
    private readonly NodeGroupPageViewModel _controlGroups;
    private readonly NodeGroupPageViewModel _temperatureZones;
    private readonly NodeBindingPageViewModel _nodeBindings;
    private readonly ConnectionPageViewModel _connections;
    private readonly PointTablePageViewModel _points;
    private readonly RecipePageViewModel _recipes;
    private readonly BusPowerViewModel _power = new();
    private readonly RunModeSwitch _run;
    private readonly ScanPageViewModel _scan = new();
    private readonly ConsolePageViewModel _console;
    private readonly LogPageViewModel _log = new(AppLog.Recent);
    private readonly StartupSettings _settings = StartupSettings.ForCurrentUser();

    private MonitorPage? _monitorPage;
    private NodeGroupPage? _controlGroupPage;
    private NodeGroupPage? _temperatureZonePage;
    private NodeBindingPage? _nodeBindingPage;
    private ConnectionPage? _connectionPage;
    private PointTablePage? _pointPage;
    private RecipePage? _recipePage;
    private ScanPage? _scanPage;
    private ConsolePage? _consolePage;
    private LogPage? _logPage;
    private BlackBoxPage? _blackBoxPage;
    private bool _confirmingClose;
    private bool _allowClose;

    internal string ProjectDirectory => _settings.ProjectDirectory;

    public MainWindow()
    {
        InitializeComponent();
        _controlGroups = new NodeGroupPageViewModel(_topology, NodeGroupKind.Control, "分组");
        _temperatureZones = new NodeGroupPageViewModel(_topology, NodeGroupKind.TemperatureZone, "温区");
        _nodeBindings = new NodeBindingPageViewModel(_topology);
        _connections = new ConnectionPageViewModel(_topology, new TransportFactory());
        _points = new PointTablePageViewModel(_topology, _connections);
        _recipes = new RecipePageViewModel(new BurnInRecipeStore(), _settings.RecipeDirectory);
        _connections.ServiceChanged += _power.Attach;
        PowerPanel.DataContext = _power;
        _run = new RunModeSwitch(_topology, _connections);
        _console = new ConsolePageViewModel(_run, _connections);
        ModeSlider.Items = ["实机", "仿真"];
        ModeSlider.SelectedIndex = 0;
        ModeSlider.PropertyChanged += OnModeSliderChanged;
        Topology.DataContext = _topology;
        DataContext = _topology;
        ShowTopology();
        Opened += OnOpened;

        _topology.ProjectSaved += () =>
        {
            if (_topology.Project is { } saved)
            {
                var tree = saved.SnapshotTree();
                AppBlackBox.Recorder.Record(BlackBoxCategory.Project, BlackBoxSeverity.Info, "Project.Saved",
                    $"保存项目“{tree.Root.Name}”（节点 {tree.NodeCount}，通道 {saved.GetChannels().Count}，总线 {saved.GetBuses().Count}）",
                    tree.Root.Id, tree.Root.Name);
            }

            SyncRuntime();
        };
        _topology.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(TopologyPageViewModel.Roots)) return;
            var project = _topology.Project as TopologyProject;
            AppBlackBox.SetContext(project?.Root.Id, _run.IsSimulating);
            if (project is not null)
                AppBlackBox.Recorder.Record(BlackBoxCategory.Project, BlackBoxSeverity.Info, "Project.Opened",
                    $"打开项目“{project.Root.Name}”", project.Root.Id, project.Root.Name);
            _scan.Attach(project, null);
            _monitor.Attach(_topology.Project);
            SyncRuntime();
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
                _connections.UseDrivers(DriverLibrary.Load(_settings.DriverDirectory));
                return _settings.DefaultProjectPath;
            }, "无法打开默认启动项目");

            _recipes.SetDirectory(_settings.RecipeDirectory);
            if (_monitor.HasCabinets) ShowMonitor();
        }
        catch (Exception ex)
        {
            var title = _settings.DefaultProjectPath is null ? "读取项目设置失败" : "无法打开默认启动项目";
            ProjectError.Show(title, ex);
        }
    }

    private void SyncRuntime()
    {
        _run.Sync();
        _console.Attach(_topology.Project as TopologyProject);
    }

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
        catch (Exception ex) { ProjectError.Show("切换实机与仿真失败", ex); }
    }

    private async void OnPowerOnClick(object? sender, RoutedEventArgs e)
    {
        try { await _power.PowerOnAsync(_connections.GetUnsavedBuses()); }
        catch (Exception ex) { ProjectError.Show("开机失败", ex); }
    }

    private async void OnPowerOffClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (await _power.PowerOffAsync() is { } reason) ProjectError.ShowLogged("关机失败", reason);
        }
        catch (Exception ex) { ProjectError.Show("关机失败", ex); }
    }

    private void OnDrawerOpened(object? sender, RoutedEventArgs e) => MonitorButton.Focus();
    private void OnDrawerClosed(object? sender, RoutedEventArgs e) => DrawerToggle.Focus();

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

        SwitchPage(_monitorPage, "产品监控", MonitorButton, showTopologyStatus: false);
    }

    private void OnTopologyClick(object? sender, RoutedEventArgs e) => ShowTopology();

    private void ShowTopology() => SwitchPage(Topology, "拓扑结构", TopologyButton, showTopologyStatus: true);

    private void OnNodeBindingClick(object? sender, RoutedEventArgs e)
    {
        if (_nodeBindingPage is null)
        {
            _nodeBindingPage = new NodeBindingPage { DataContext = _nodeBindings };
            _nodeBindingPage.NavigateToTopologyRequested += (_, _) => ShowTopology();
            _nodeBindingPage.SaveRequested += async (_, _) => { await Topology.TrySaveAsync(this); _nodeBindings.Reload(); };
        }

        _nodeBindings.Reload();
        SwitchPage(_nodeBindingPage, "节点绑定", NodeBindingButton, showTopologyStatus: true);
    }

    private void OnConnectionClick(object? sender, RoutedEventArgs e) => ShowConnections();

    private void ShowConnections()
    {
        if (_connectionPage is null)
        {
            _connectionPage = new ConnectionPage { DataContext = _connections };
            _connectionPage.NavigateToTopologyRequested += (_, _) => ShowTopology();
            _connectionPage.SaveRequested += async (_, _) => await Topology.TrySaveAsync(this);
        }

        _connections.Reload();
        SwitchPage(_connectionPage, "连接管理", ConnectionButton, showTopologyStatus: true);
    }

    private void OnPointTableClick(object? sender, RoutedEventArgs e)
    {
        if (_pointPage is null)
        {
            _pointPage = new PointTablePage { DataContext = _points };
            _pointPage.NavigateRequested += (_, _) => { if (_points.HasProject) ShowConnections(); else ShowTopology(); };
            _pointPage.SaveRequested += async (_, _) => { await Topology.TrySaveAsync(this); _points.Reload(); };
        }

        _points.Reload();
        SwitchPage(_pointPage, "点位表", PointTableButton, showTopologyStatus: true);
    }

    private void OnControlGroupClick(object? sender, RoutedEventArgs e) => ShowControlGroups();

    private void ShowControlGroups() => ShowGroups(ref _controlGroupPage, _controlGroups, "控制分组", ControlGroupButton);

    private void OnTemperatureZoneClick(object? sender, RoutedEventArgs e) =>
        ShowGroups(ref _temperatureZonePage, _temperatureZones, "温区设定", TemperatureZoneButton);

    private void ShowGroups(ref NodeGroupPage? page, NodeGroupPageViewModel groups, string title, Button button)
    {
        if (page is null)
        {
            page = new NodeGroupPage { DataContext = groups };
            page.NavigateToTopologyRequested += (_, _) => ShowTopology();
            page.SaveRequested += async (_, _) => { await Topology.TrySaveAsync(this); groups.Reload(); };
        }

        groups.Reload();
        SwitchPage(page, title, button, showTopologyStatus: true);
    }

    private void OnRecipeClick(object? sender, RoutedEventArgs e)
    {
        try { _recipes.Reload(); }
        catch (Exception ex) { ProjectError.Show("读取配方目录失败", ex); }
        SwitchPage(_recipePage ??= new RecipePage { DataContext = _recipes }, "测试配方", RecipeButton, showTopologyStatus: false);
    }

    private async void OnScanClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        if (!await Topology.CanLeaveProjectAsync(this)) return;
        _scan.Attach(_topology.Project as TopologyProject, _topology.SelectedNode?.Id);
        SwitchPage(_scanPage ??= new ScanPage { DataContext = _scan }, "条码扫描", ScanButton, showTopologyStatus: false);
    }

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

        SwitchPage(_consolePage, "控制台", ConsoleButton, showTopologyStatus: false);
    }

    private void OnLogClick(object? sender, RoutedEventArgs e) =>
        SwitchPage(_logPage ??= new LogPage { DataContext = _log }, "日志", LogButton, showTopologyStatus: false);

    private void OnBlackBoxClick(object? sender, RoutedEventArgs e) =>
        SwitchPage(_blackBoxPage ??= new BlackBoxPage(new BlackBoxPageViewModel(AppBlackBox.QueryService)),
            "黑匣子", BlackBoxButton, showTopologyStatus: false);

    private void SwitchPage(Control page, string title, Button activeButton, bool showTopologyStatus)
    {
        MainContent.IsPaneOpen = false;
        MainContent.Content = page;
        CurrentPageTitle.Text = title;
        TopologyStatusText.IsVisible = showTopologyStatus;
        Button[] navButtons = [MonitorButton, TopologyButton, NodeBindingButton, ConnectionButton,
            PointTableButton, ControlGroupButton, TemperatureZoneButton, RecipeButton, ScanButton, ConsoleButton, LogButton, BlackBoxButton];
        foreach (var button in navButtons) button.Classes.Set("current", ReferenceEquals(button, activeButton));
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

        var drivers = _settings.DriverDirectory;
        var recipes = _settings.RecipeDirectory;
        await settings.ShowDialog(this);
        if (_settings.DriverDirectory != drivers) await ReloadDriversAsync();
        if (_settings.RecipeDirectory != recipes)
        {
            try { _recipes.SetDirectory(_settings.RecipeDirectory); }
            catch (Exception ex) { ProjectError.Show("读取配方目录失败", ex); }
        }
    }

    private async Task ReloadDriversAsync()
    {
        try
        {
            var library = await Task.Run(() => DriverLibrary.Load(_settings.DriverDirectory));
            _connections.UseDrivers(library);
            _console.Attach(_topology.Project as TopologyProject);
            _connections.Reload();
            _points.Reload();
            if (library.Failures.Count > 0)
                ProjectError.ShowLogged("部分驱动没有加载", string.Join('\n', library.Failures));
            else if (library.Models.Count == 0) ProjectError.Show("没有加载到驱动", _settings.DriverDirectory);
        }
        catch (Exception ex)
        {
            AppBlackBox.Recorder.Record(BlackBoxCategory.System, BlackBoxSeverity.Fault, "System.DriversLoadFailed",
                $"加载驱动失败：{ex.Message}");
            ProjectError.Show("加载驱动失败", ex);
        }
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _allowClose) return;
        if (_confirmingClose || _topology.IsBusy || _scan.IsBusy) { e.Cancel = true; return; }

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
