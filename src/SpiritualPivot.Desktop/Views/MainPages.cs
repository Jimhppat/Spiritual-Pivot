using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

/// <summary>主窗体各业务子页面的惰性创建与事件装配。</summary>
internal sealed class MainPages(
    TopologyPageViewModel topology,
    MonitorPageViewModel monitor,
    PartitionPageViewModel partitions,
    ParameterPageViewModel parameters,
    NodeBindingPageViewModel nodeBindings,
    ConnectionPageViewModel connections,
    PointTablePageViewModel points,
    RecipePageViewModel recipes,
    ScanPageViewModel scan,
    ConsolePageViewModel console,
    LogPageViewModel log,
    Action showTopology,
    Action showPartitions,
    Action showConnections,
    Action showPoints,
    Func<Task> saveTopologyAsync)
{
    private MonitorPage? _monitorPage;
    private PartitionPage? _partitionPage;
    private ParameterPage? _parameterPage;
    private NodeBindingPage? _nodeBindingPage;
    private ConnectionPage? _connectionPage;
    private PointTablePage? _pointPage;
    private RecipePage? _recipePage;
    private ScanPage? _scanPage;
    private ConsolePage? _consolePage;
    private LogPage? _logPage;
    private BlackBoxPage? _blackBoxPage;

    public MonitorPage Monitor()
    {
        if (_monitorPage is null)
        {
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
            _partitionPage.SaveRequested += async (_, _) => { await saveTopologyAsync(); partitions.Reload(); };
        }

        partitions.Reload();
        return _partitionPage;
    }

    public NodeBindingPage NodeBindings()
    {
        if (_nodeBindingPage is null)
        {
            _nodeBindingPage = new NodeBindingPage { DataContext = nodeBindings };
            _nodeBindingPage.NavigateToTopologyRequested += (_, _) => showTopology();
            _nodeBindingPage.SaveRequested += async (_, _) => { await saveTopologyAsync(); nodeBindings.Reload(); };
        }

        nodeBindings.Reload();
        return _nodeBindingPage;
    }

    public ConnectionPage Connections()
    {
        if (_connectionPage is null)
        {
            _connectionPage = new ConnectionPage { DataContext = connections };
            _connectionPage.NavigateToTopologyRequested += (_, _) => showTopology();
            _connectionPage.SaveRequested += async (_, _) => await saveTopologyAsync();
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
            _pointPage.SaveRequested += async (_, _) => { await saveTopologyAsync(); points.Reload(); };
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
            _parameterPage.ConfigureRequested += (_, _) =>
            {
                if (!parameters.IsZones)
                {
                    showPoints();
                    return;
                }

                partitions.ShowTemperatureZones();
                showPartitions();
            };
        }

        parameters.Reload();
        return _parameterPage;
    }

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
}
