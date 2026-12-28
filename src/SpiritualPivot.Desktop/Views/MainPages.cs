using Avalonia.Controls;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Persistence.Analytics;

namespace SpiritualPivot.Desktop.Views;

/// <summary>主窗体各子页面与控制台窗体的创建和装配。</summary>
internal sealed class MainPages(
    Window owner,
    MonitorPageViewModel monitor,
    PartitionPageViewModel partitions,
    ParameterPageViewModel parameters,
    ChannelMapPageViewModel channelMap,
    ConnectionPageViewModel connections,
    PointTablePageViewModel points,
    FlowsPageViewModel flows,
    RecipePageViewModel recipes,
    ScanPageViewModel scan,
    ConsoleViewModel console,
    LogPageViewModel log,
    RunModeSwitch run,
    Action showTopology,
    Action showPartitions,
    Action showConnections,
    Action showPoints,
    Func<Task> saveTopologyAsync) : IDisposable
{
    private MonitorPage? _monitorPage;
    private PartitionPage? _partitionPage;
    private ParameterPage? _parameterPage;
    private ChannelMapPage? _channelMapPage;
    private ConnectionPage? _connectionPage;
    private PointTablePage? _pointPage;
    private FlowsPage? _flowsPage;
    private RecipePage? _recipePage;
    private ScanPage? _scanPage;
    private ConsoleWindow? _consoleWindow;
    private LogPage? _logPage;
    private BlackBoxPage? _blackBoxPage;
    private AnalyticsPage? _analyticsPage;

    public MonitorPage Monitor()
    {
        if (_monitorPage is null)
        {
            monitor.ConfigureSources(
                console.RecipePlanOf,
                () => run.Runtime,
                scan.CaptureMonitorSource);
            _monitorPage = new MonitorPage { DataContext = monitor };
            _monitorPage.NavigateToTopologyRequested += (_, _) => showTopology();
            _monitorPage.ConsoleRequested += (_, cabinetId) => OpenConsole(cabinetId);
        }

        return _monitorPage;
    }

    public PartitionPage Partitions()
    {
        if (_partitionPage is null)
        {
            _partitionPage = new PartitionPage { DataContext = partitions };
            _partitionPage.NavigateToTopologyRequested += (_, _) => showTopology();
            _partitionPage.SaveRequested += (_, _) => SaveAndReload(partitions.Reload);
        }

        partitions.Reload();
        return _partitionPage;
    }

    public ChannelMapPage ChannelMap()
    {
        if (_channelMapPage is null)
        {
            _channelMapPage = new ChannelMapPage { DataContext = channelMap };
            _channelMapPage.NavigateToTopologyRequested += (_, _) => showTopology();
            _channelMapPage.SaveRequested += (_, _) => SaveAndReload(channelMap.Reload);
        }

        channelMap.Reload();
        return _channelMapPage;
    }

    public ConnectionPage Connections()
    {
        if (_connectionPage is null)
        {
            _connectionPage = new ConnectionPage { DataContext = connections };
            _connectionPage.NavigateToTopologyRequested += (_, _) => showTopology();
            _connectionPage.SaveRequested += (_, _) => SaveAndReload();
        }

        connections.Reload();
        return _connectionPage;
    }

    public PointTablePage Points()
    {
        if (_pointPage is null)
        {
            _pointPage = new PointTablePage { DataContext = points };
            _pointPage.NavigateRequested += (_, _) =>
            {
                if (points.HasProject) showConnections();
                else showTopology();
            };
            _pointPage.SaveRequested += (_, _) => SaveAndReload(points.Reload);
        }

        points.Reload();
        return _pointPage;
    }

    public ParameterPage Parameters()
    {
        if (_parameterPage is null)
        {
            _parameterPage = new ParameterPage { DataContext = parameters };
            _parameterPage.NavigateToTopologyRequested += (_, _) => showTopology();
            _parameterPage.NavigateToPointsRequested += (_, _) => showPoints();
        }

        parameters.Reload();
        return _parameterPage;
    }

    public FlowsPage Flows() => _flowsPage ??= new FlowsPage { DataContext = flows };

    public RecipePage Recipes() => _recipePage ??= new RecipePage { DataContext = recipes };

    public ScanPage Scan() => _scanPage ??= new ScanPage { DataContext = scan };

    public LogPage Log() => _logPage ??= new LogPage { DataContext = log };

    public BlackBoxPage BlackBox() =>
        _blackBoxPage ??= new BlackBoxPage(new BlackBoxPageViewModel(AppBlackBox.QueryService));

    /// <summary>每次进入都按当前项目重新读取。</summary>
    public AnalyticsPage Analytics(Guid? projectId)
    {
        _analyticsPage ??= new AnalyticsPage(new AnalyticsPageViewModel(new SqliteProductionStore(), new FileProductionReportExporter()));
        _analyticsPage.ViewModel.Activate(projectId);
        return _analyticsPage;
    }

    public void CloseConsole() => _consoleWindow?.Close();

    /// <summary>窗体不超过所在屏幕的可用范围。</summary>
    internal static void FitScreen(Window window, Window owner)
    {
        if (owner.Screens.ScreenFromWindow(owner) is not { } screen) return;
        var area = screen.WorkingArea.Size.ToSize(screen.Scaling);
        window.Width = Math.Min(window.Width, area.Width - 48);
        window.Height = Math.Min(window.Height, area.Height - 64);
    }

    public void Dispose()
    {
        monitor.CancelScanRefresh();
        (_blackBoxPage?.DataContext as IDisposable)?.Dispose();
        _analyticsPage?.ViewModel.Dispose();
    }

    // 只开一个控制台，正在扫码时不换柜体。
    private void OpenConsole(Guid cabinetId)
    {
        if (_consoleWindow is { } opened)
        {
            if (!opened.IsScanning) console.ShowCabinet(cabinetId);
            if (opened.WindowState == WindowState.Minimized) opened.WindowState = WindowState.Normal;
            opened.Activate();
            return;
        }

        var window = new ConsoleWindow(console);
        window.Closed += (_, _) => _consoleWindow = null;
        window.ScanFinished += (_, _) => _ = monitor.RefreshScansAsync();
        window.NavigateToControlGroupsRequested += (_, _) =>
        {
            window.Close();
            partitions.ShowControlGroups();
            showPartitions();
        };
        console.ShowCabinet(cabinetId);
        FitScreen(window, owner);
        _consoleWindow = window;
        window.Show(owner);
    }

    private async void SaveAndReload(Action? reload = null)
    {
        try
        {
            await saveTopologyAsync();
            reload?.Invoke();
        }
        catch (Exception ex) { AppLog.Failure("项目", "保存项目失败", ex); }
    }
}
