using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Auth;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Communication;
using SpiritualPivot.Desktop.Controls;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Drivers;
using SpiritualPivot.Kernel.Auth;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly AuthSession? _auth;
    private readonly TopologyPageViewModel _topology = new();
    private readonly MonitorPageViewModel _monitor = new();
    private readonly PartitionPageViewModel _partitions;
    private readonly ParameterPageViewModel _parameters;
    private readonly ChannelMapPageViewModel _channelMap;
    private readonly ConnectionPageViewModel _connections;
    private readonly PointTablePageViewModel _points;
    private readonly FlowsPageViewModel _flows;
    private readonly RecipePageViewModel _recipes;
    private readonly BusPowerViewModel _power = new();
    private readonly RunModeSwitch _run;
    private readonly ScanPageViewModel _scan = new();
    private readonly ConsolePageViewModel _console;
    private readonly ResetViewModel _reset;
    private readonly LogPageViewModel _log = new(AppLog.Recent);
    private readonly StartupSettings _settings = StartupSettings.ForCurrentUser();
    private readonly MainPages _pages;
    private bool _confirmingClose;
    private bool _allowClose;

    internal string ProjectDirectory => _settings.ProjectDirectory;

    public MainWindow() : this(null) { }

    internal MainWindow(AuthSession? auth)
    {
        InitializeComponent();
        _auth = auth;
        _partitions = new PartitionPageViewModel(_topology);
        _connections = new ConnectionPageViewModel(_topology, new TransportFactory());
        _channelMap = new ChannelMapPageViewModel(_topology, _connections);
        var sender = new PointSender(_connections, () => _auth?.CurrentUser?.Role);
        _parameters = new ParameterPageViewModel(_topology, _connections, sender);
        _points = new PointTablePageViewModel(_topology, _connections, sender);
        var recipeStore = new BurnInRecipeStore();
        var flowStore = new TestFlowStore();
        var flowDir = FlowDirectoryOf(_settings.RecipeDirectory);
        _recipes = new RecipePageViewModel(recipeStore, flowStore, _settings.RecipeDirectory, flowDir);
        _flows = new FlowsPageViewModel(flowStore, flowDir, _recipes.RecipesReferencingFlow);
        _run = new RunModeSwitch(_topology, _connections);
        _console = new ConsolePageViewModel(_run, _connections, recipeStore, flowStore, _settings.RecipeDirectory, flowDir);
        _reset = new ResetViewModel(_run, _connections);
        _pages = new MainPages(
            _monitor, _partitions, _parameters, _channelMap,
            _connections, _points, _flows, _recipes, _scan, _console, _log, _run,
            ShowTopology, ShowPartitions, ShowConnections, ShowPoints, () => Topology.TrySaveAsync(this));

        WireControls();
        WireTopologyEvents();
    }

    private void WireControls()
    {
        _connections.ServiceChanged += _power.Attach;
        PowerPanel.DataContext = _power;
        ResetButton.DataContext = _reset;
        _reset.Failed += ProjectError.ShowLogged;
        _connections.BeforeDisconnectAsync = _reset.WhenIdleAsync;

        ModeSlider.Items = ["实机", "仿真"];
        ModeSlider.SelectedIndex = 0;
        ModeSlider.PropertyChanged += OnModeSliderChanged;
        Topology.DataContext = _topology;
        DataContext = _topology;
        if (_auth is not null) _auth.CurrentUserChanged += OnCurrentUserChanged;

        ShowTopology();
        Opened += OnOpened;
    }

    private void WireTopologyEvents()
    {
        _topology.ProjectSaved += OnProjectSaved;
        _topology.PropertyChanged += OnTopologyPropertyChanged;
    }

    private void OnProjectSaved()
    {
        if (_topology.Project is { } saved)
        {
            var tree = saved.SnapshotTree();
            AppBlackBox.Recorder.Record(BlackBoxCategory.Project, BlackBoxSeverity.Info, "Project.Saved",
                $"保存项目“{tree.Root.Name}”（节点 {tree.NodeCount}，通道 {saved.GetChannels().Count}，总线 {saved.GetBuses().Count}）",
                tree.Root.Id, tree.Root.Name);
        }

        SyncRuntime();
    }

    private void OnTopologyPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TopologyPageViewModel.Roots)) return;
        var project = _topology.Project as TopologyProject;
        AppBlackBox.SetContext(project?.Root.Id, _run.IsSimulating);
        if (project is not null)
            AppBlackBox.Recorder.Record(BlackBoxCategory.Project, BlackBoxSeverity.Info, "Project.Opened",
                $"打开项目“{project.Root.Name}”", project.Root.Id, project.Root.Name);
        _scan.Attach(project, null);
        SyncRuntime();
        if (MainContent.Content is AnalyticsPage) _pages.Analytics(project?.Root.Id);
    }

    private void OnCurrentUserChanged(UserAccount? user)
    {
        _parameters.Reload();
        _points.Reload();
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        try
        {
            var (library, defaultPath, recipeDir) = await Task.Run(() =>
            {
                _settings.Load();
                return (DriverLibrary.Load(_settings.DriverDirectory), _settings.DefaultProjectPath, _settings.RecipeDirectory);
            });
            _connections.UseDrivers(library);
            await Topology.OpenProjectAsync(() => defaultPath, "无法打开默认启动项目");

            SyncRecipeDirectories(recipeDir);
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
        var project = _topology.Project as TopologyProject;
        _console.Attach(project);
        _monitor.Attach(project);
        _reset.Attach(project);
        if (MainContent.Content is MonitorPage) _ = _monitor.RefreshScansAsync();
    }

    private async void OnModeSliderChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != CabinetCapsuleSlider.SelectedIndexProperty) return;
        var simulating = ModeSlider.SelectedIndex == 1;
        if (simulating == _run.IsSimulating) return;
        ModeSlider.SelectedIndex = _run.IsSimulating ? 1 : 0;
        if (_topology.IsBusy || _scan.IsBusy) return;
        try
        {
            await _run.SwitchAsync(simulating);
            ModeSlider.SelectedIndex = _run.IsSimulating ? 1 : 0;
            InfoBar.Classes.Set("simulating", _run.IsSimulating);
            _scan.IsSimulated = _run.IsSimulating;
            SyncRuntime();
        }
        catch (Exception ex) { ProjectError.Show("切换实机与仿真失败", ex); }
    }

    private async void OnResetClick(object? sender, RoutedEventArgs e)
    {
        // 只有一个点位时直接复位，不用再选。
        if (_reset.Items is [var only]) await RunSafeAsync("复位失败", () => _reset.RunAsync(only));
        else FlyoutBase.ShowAttachedFlyout(ResetButton);
    }

    private async void OnPowerOnClick(object? sender, RoutedEventArgs e) =>
        await RunSafeAsync("开机失败", () => _power.PowerOnAsync(_connections.GetUnsavedBuses()));

    private async void OnPowerOffClick(object? sender, RoutedEventArgs e) => await RunSafeAsync("关机失败", async () =>
    {
        await _reset.WhenIdleAsync();
        if (await _power.PowerOffAsync() is { } reason) ProjectError.ShowLogged("关机失败", reason);
    });

    private void OnDrawerOpened(object? sender, RoutedEventArgs e) => MonitorButton.Focus();
    private void OnDrawerClosed(object? sender, RoutedEventArgs e) => DrawerToggle.Focus();

    private async void OnMonitorClick(object? sender, RoutedEventArgs e) => await RunSafeAsync("打开产品监控失败", async () =>
    {
        MainContent.IsPaneOpen = false;
        if (!await Topology.CanLeaveProjectAsync(this)) return;
        _console.SetVisible(false);
        _console.Attach(_topology.Project as TopologyProject);
        _monitor.Attach(_topology.Project);
        ShowMonitor();
    });

    private void ShowMonitor()
    {
        SwitchPage(_pages.Monitor(), "产品监控", MonitorButton, showTopologyStatus: false);
        _ = _monitor.RefreshScansAsync();
    }

    private void OnTopologyClick(object? sender, RoutedEventArgs e) => ShowTopology();
    private void ShowTopology() => SwitchPage(Topology, "拓扑结构", TopologyButton, showTopologyStatus: true);
    private void OnPartitionClick(object? sender, RoutedEventArgs e) => ShowPartitions();
    private void ShowPartitions() => SwitchPage(_pages.Partitions(), "逻辑分区", PartitionButton, showTopologyStatus: true);
    private void OnChannelMapClick(object? sender, RoutedEventArgs e) =>
        SwitchPage(_pages.ChannelMap(), "通道映射", ChannelMapButton, showTopologyStatus: true);
    private void OnConnectionClick(object? sender, RoutedEventArgs e) => ShowConnections();
    private void ShowConnections() => SwitchPage(_pages.Connections(), "连接管理", ConnectionButton, showTopologyStatus: true);
    private void OnPointTableClick(object? sender, RoutedEventArgs e) => ShowPoints();
    private void ShowPoints() => SwitchPage(_pages.Points(), "点位表", PointTableButton, showTopologyStatus: true);
    private void OnParameterClick(object? sender, RoutedEventArgs e) =>
        SwitchPage(_pages.Parameters(), "参数设定", ParameterButton, showTopologyStatus: true);

    private void OnFlowClick(object? sender, RoutedEventArgs e) => ShowFlows();

    private void ShowFlows()
    {
        try { _flows.Reload(); }
        catch (Exception ex) { ProjectError.Show("读取测试流程目录失败", ex); }
        SwitchPage(_pages.Flows(), "测试流程", FlowButton, showTopologyStatus: false);
    }

    private void OnRecipeClick(object? sender, RoutedEventArgs e) => ShowRecipes();

    private void ShowRecipes()
    {
        try { _recipes.Reload(); }
        catch (Exception ex) { ProjectError.Show("读取配方目录失败", ex); }
        SwitchPage(_pages.Recipes(), "测试配方", RecipeButton, showTopologyStatus: false);
    }

    private async void OnScanClick(object? sender, RoutedEventArgs e) => await RunSafeAsync("打开条码扫描失败", async () =>
    {
        MainContent.IsPaneOpen = false;
        if (!await Topology.CanLeaveProjectAsync(this)) return;
        _scan.Attach(_topology.Project as TopologyProject, _topology.SelectedNode?.Id);
        SwitchPage(_pages.Scan(), "条码扫描", ScanButton, showTopologyStatus: false);
    });

    private async void OnConsoleClick(object? sender, RoutedEventArgs e) => await RunSafeAsync("打开控制台失败", async () =>
    {
        MainContent.IsPaneOpen = false;
        if (!await Topology.CanLeaveProjectAsync(this)) return;
        _console.Attach(_topology.Project as TopologyProject);
        SwitchPage(_pages.Console(), "控制台", ConsoleButton, showTopologyStatus: false);
    });

    private void OnAnalyticsClick(object? sender, RoutedEventArgs e) =>
        SwitchPage(_pages.Analytics((_topology.Project as TopologyProject)?.Root.Id), "产能分析", AnalyticsButton, showTopologyStatus: false);

    private void OnLogClick(object? sender, RoutedEventArgs e) =>
        SwitchPage(_pages.Log(), "日志", LogButton, showTopologyStatus: false);

    private void OnBlackBoxClick(object? sender, RoutedEventArgs e) =>
        SwitchPage(_pages.BlackBox(), "黑匣子", BlackBoxButton, showTopologyStatus: false);

    private void SwitchPage(Control page, string title, Button activeButton, bool showTopologyStatus)
    {
        MainContent.IsPaneOpen = false;
        MainContent.Content = page;
        CurrentPageTitle.Text = title;
        TopologyStatusText.IsVisible = showTopologyStatus;
        Button[] navButtons = [MonitorButton, TopologyButton, PartitionButton, ChannelMapButton, ConnectionButton,
            PointTableButton, ParameterButton, FlowButton, RecipeButton, ScanButton, ConsoleButton, AnalyticsButton,
            LogButton, BlackBoxButton];
        foreach (var button in navButtons) button.Classes.Set("current", ReferenceEquals(button, activeButton));
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e) => await RunSafeAsync("打开设置失败", async () =>
    {
        MainContent.IsPaneOpen = false;
        var currentPath = (_topology.Project as TopologyProject)?.DatabaseFilePath;
        var settings = new SettingsWindow(_settings, currentPath, _auth);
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
            try { SyncRecipeDirectories(_settings.RecipeDirectory); }
            catch (Exception ex) { ProjectError.Show("读取配方目录失败", ex); }
        }
    });

    private async Task RunSafeAsync(string title, Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { ProjectError.Show(title, ex); }
    }

    private static string FlowDirectoryOf(string recipeDirectory) => Path.Combine(recipeDirectory, "Flows");

    private void SyncRecipeDirectories(string recipeDirectory)
    {
        var flowDir = FlowDirectoryOf(recipeDirectory);
        _flows.SetDirectory(flowDir);
        _recipes.SetDirectories(recipeDirectory, flowDir);
        _console.SetRecipeDirectories(recipeDirectory, flowDir);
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
            _parameters.Reload();
            _channelMap.Reload();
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
            if (_flows.Editor is { IsDirty: true })
            {
                ShowFlows();
                if (!await _pages.Flows().CanLeaveEditorAsync(this)) return;
            }
            if (_recipes.Editor is { IsDirty: true })
            {
                ShowRecipes();
                if (!await _pages.Recipes().CanLeaveEditorAsync(this)) return;
            }
            IsEnabled = false;
            _points.StopReading();
            _parameters.SetVisible(false);
            _console.SetVisible(false);
            await _connections.DisposeAsync();
            _console.Attach(null);
            await _run.DisposeAsync();
            _allowClose = true;
        }
        catch (Exception ex)
        {
            IsEnabled = true;
            if (MainContent.Content is ParameterPage) _parameters.SetVisible(true);
            else if (MainContent.Content is ConsolePage) _console.SetVisible(true);
            ProjectError.Show("释放项目连接失败", ex);
        }
        finally { _confirmingClose = false; }
        if (_allowClose) Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_auth is not null) _auth.CurrentUserChanged -= OnCurrentUserChanged;
        _monitor.Dispose();
        _log.Dispose();
        _scan.Dispose();
        _pages.Dispose();
        base.OnClosed(e);
    }
}
