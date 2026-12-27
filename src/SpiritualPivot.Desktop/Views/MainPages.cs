using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Persistence.Analytics;

namespace SpiritualPivot.Desktop.Views;

/// <summary>主窗体各业务子页面的惰性创建与事件装配。</summary>
internal sealed class MainPages(
    MonitorPageViewModel monitor,
    PartitionPageViewModel partitions,
    ParameterPageViewModel parameters,
    ChannelMapPageViewModel channelMap,
    ConnectionPageViewModel connections,
    PointTablePageViewModel points,
    FlowsPageViewModel flows,
    RecipePageViewModel recipes,
    ScanPageViewModel scan,
    ConsolePageViewModel console,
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
    private ConsolePage? _consolePage;
    private LogPage? _logPage;
    private BlackBoxPage? _blackBoxPage;
    private AnalyticsPage? _analyticsPage;

    public MonitorPage Monitor()
    {
        if (_monitorPage is null)
        {
            monitor.ConfigureSources(
                id => console.Items.OfType<ConsoleGroupItemViewModel>().FirstOrDefault(group => group.GroupId == id)?.RecipePlan,
                () => run.Runtime,
                scan.CaptureMonitorSource);
            _monitorPage = new MonitorPage { DataContext = monitor };
            _monitorPage.NavigateToTopologyRequested += (_, _) => showTopology();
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

    public ConsolePage Console()
    {
        if (_consolePage is null)
        {
            _consolePage = new ConsolePage { DataContext = console };
            _consolePage.NavigateToTopologyRequested += (_, _) => showTopology();
            _consolePage.NavigateToControlGroupsRequested += (_, _) =>
            {
                partitions.ShowControlGroups();
                showPartitions();
            };
        }

        return _consolePage;
    }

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

    public void Dispose()
    {
        monitor.CancelScanRefresh();
        (_blackBoxPage?.DataContext as IDisposable)?.Dispose();
        _analyticsPage?.ViewModel.Dispose();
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
