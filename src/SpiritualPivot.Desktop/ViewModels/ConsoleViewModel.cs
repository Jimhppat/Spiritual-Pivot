using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Functions;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制台视图模型，列出一个柜体的全部控制组。</summary>
public sealed class ConsoleViewModel : INotifyPropertyChanged
{
    private readonly RunModeSwitch _run;
    private readonly ConnectionPageViewModel _connections;
    private readonly IBurnInRecipeStore _recipeStore;
    private readonly ITestFlowStore _flowStore;
    private readonly Dictionary<Guid, string> _selectedRecipes = [];
    private IReadOnlyList<ConsoleItemViewModel> _all = [];
    private IReadOnlyList<ConsoleRecipeOption> _recipes = [ConsoleRecipeOption.None];
    private string _recipeDirectory;
    private string _flowDirectory;
    private TopologyProject? _project;
    private bool _isSimulating;
    private Guid? _cabinetId;

    internal ConsoleViewModel(
        RunModeSwitch run,
        ConnectionPageViewModel connections,
        IBurnInRecipeStore recipeStore,
        ITestFlowStore flowStore,
        string recipeDirectory,
        string flowDirectory) =>
        (_run, _connections, _recipeStore, _flowStore, _recipeDirectory, _flowDirectory) =
            (run, connections, recipeStore, flowStore, recipeDirectory, flowDirectory);

    /// <summary>重新挂载后触发，参数为是否换了项目或模式。</summary>
    internal event Action<bool>? Attached;

    public string Title { get; private set; } = "控制台";

    /// <summary>当前柜体仍在项目中。</summary>
    internal bool HasCabinet { get; private set; }

    /// <summary>启停点位在前，控制组在后。</summary>
    public IReadOnlyList<ConsoleItemViewModel> Items { get; private set; } = [];
    public bool HasItems => Items.Count > 0;

    /// <summary>切换显示的柜体，窗体关闭时传空。</summary>
    internal void ShowCabinet(Guid? cabinetId)
    {
        _cabinetId = cabinetId;
        SyncCabinet();
    }

    /// <summary>控制组当前的配方，没有选择时为空。</summary>
    internal GroupRecipePlan? RecipePlanOf(Guid groupId) =>
        _all.OfType<ConsoleGroupItemViewModel>().FirstOrDefault(group => group.GroupId == groupId)?.RecipePlan;

    internal void SetRecipeDirectories(string recipeDirectory, string flowDirectory)
    {
        (_recipeDirectory, _flowDirectory) = (recipeDirectory, flowDirectory);
        ReloadRecipes();
    }

    /// <summary>重新读取配方与流程，保留各组的选择。</summary>
    internal void ReloadRecipes()
    {
        if (_project is null) return;
        LoadRecipes();
        foreach (var group in _all.OfType<ConsoleGroupItemViewModel>())
            group.UseRecipes(_recipes, FindSavedRecipe(group.GroupId));
    }

    /// <summary>挂载已保存项目并刷新列表。</summary>
    public void Attach(TopologyProject? project)
    {
        // 同一项目保留各组选过的配方，切换项目时清空。
        var sameProject = ReferenceEquals(_project, project);
        var switched = !sameProject || _isSimulating != _run.IsSimulating;
        if (!sameProject) _selectedRecipes.Clear();
        (_project, _isSimulating) = (project, _run.IsSimulating);
        if (project is not null) LoadRecipes();
        foreach (var item in _all) item.Close();
        _all = project is null ? [] : CreateItems(project);
        SyncCabinet();
        Attached?.Invoke(switched);
    }

    /// <summary>定时重算通道失联与运行状态。</summary>
    internal void Refresh()
    {
        foreach (var item in Items) item.Refresh();
    }

    /// <summary>为分组扫码弹窗创建独立扫码视图模型。</summary>
    internal ScanPageViewModel CreateScan()
    {
        var scan = new ScanPageViewModel { IsSimulated = _run.IsSimulating };
        scan.Attach(_project ?? throw new InvalidOperationException("当前没有打开项目。"), scopeNodeId: null);
        return scan;
    }

    // 只读取窗体里正在显示的点位。
    private void SyncCabinet()
    {
        var cabinet = _cabinetId is Guid id && _project is { } project && project.TryGetNode(id, out var node) ? node : null;
        HasCabinet = cabinet is not null;
        Title = cabinet is null ? "控制台" : $"{cabinet.Name} 控制台";
        Items = cabinet is null ? [] : [.. _all.Where(item => item.IsIn(cabinet.Id))];
        foreach (var item in _all) item.Watch(cabinet is not null && item.IsIn(cabinet.Id));
        Notify(nameof(Title), nameof(Items), nameof(HasItems));
    }

    private void LoadRecipes()
    {
        try
        {
            var flows = new Dictionary<Guid, TestFlow>();
            foreach (var doc in _flowStore.List(_flowDirectory).Items)
                flows.TryAdd(doc.Flow.Id, doc.Flow);

            var options = new List<ConsoleRecipeOption> { ConsoleRecipeOption.None };
            foreach (var doc in _recipeStore.List(_recipeDirectory).Items)
            {
                var label = string.IsNullOrWhiteSpace(doc.Recipe.ProductName)
                    ? doc.Recipe.Name
                    : $"{doc.Recipe.Name} · {doc.Recipe.ProductName}";
                var flow = doc.Recipe.FlowId is { } id && flows.TryGetValue(id, out var found) ? found : null;
                options.Add(new(doc.FilePath, label, doc.Recipe, flow));
            }
            _recipes = options;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            AppLog.Failure("控制台", "读取测试配方目录失败", ex);
            _recipes = [ConsoleRecipeOption.None];
        }

        PruneMissingSelections();
    }

    private void PruneMissingSelections()
    {
        var validPaths = _recipes.Where(o => o.FilePath is not null)
            .Select(o => o.FilePath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var stale in _selectedRecipes.Where(e => !validPaths.Contains(e.Value)).Select(e => e.Key).ToArray())
            _selectedRecipes.Remove(stale);
    }

    private ConsoleRecipeOption FindSavedRecipe(Guid groupId) =>
        _selectedRecipes.TryGetValue(groupId, out var path)
            ? _recipes.FirstOrDefault(o => string.Equals(o.FilePath, path, StringComparison.OrdinalIgnoreCase))
              ?? ConsoleRecipeOption.None
            : ConsoleRecipeOption.None;

    private void RememberRecipe(Guid groupId, string? filePath)
    {
        if (filePath is null) _selectedRecipes.Remove(groupId);
        else _selectedRecipes[groupId] = filePath;
    }

    private ConsoleItemViewModel[] CreateItems(TopologyProject project)
    {
        var busList = project.GetBuses();
        var deviceList = project.GetDevices();
        var buses = busList.ToDictionary(bus => bus.Id, bus => bus.Name);
        var devices = deviceList.ToDictionary(device => device.Id, device => $"{buses[device.BusId]} / {device.Name}");
        var hardware = new HardwareRouteContext(
            project.GetChannels(),
            project.GetChannelBindings(),
            busList,
            deviceList,
            _connections.Drivers.ModelOf,
            RequireHardwareBindings: !_run.IsSimulating);
        return
        [
            .. CreatePoints(project),
            .. _run.Plans.Select(plan => new ConsoleGroupItemViewModel(
                plan, devices, hardware, _run.Runtime, _recipes, FindSavedRecipe(plan.GroupId), RememberRecipe))
        ];
    }

    private IEnumerable<ConsolePointItemViewModel> CreatePoints(TopologyProject project)
    {
        var tree = project.SnapshotTree();
        return FunctionPoints.Of(project, PointFunction.StartStop).Where(item => item.Point.Role == PointRole.None)
            .Select(item => new ConsolePointItemViewModel(item.Device, item.Name, CabinetsOf(tree, item.Point),
                _run.IsSimulating ? null : StartStop.Open(_connections.PointsFor(item.Device), item.Device, item.Point)));
    }

    // 找不到所在柜体的点位，每个柜体都显示。
    private IReadOnlyList<Guid>? CabinetsOf(TopologyTree tree, PlcPoint point)
    {
        if (point.NodeId is Guid nodeId) return [tree.GetCabinet(nodeId).Id];
        return point.ControlGroupId is Guid groupId &&
            _run.Plans.FirstOrDefault(plan => plan.GroupId == groupId) is { CabinetIds: { Count: > 0 } cabinets } ? cabinets : null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }
}
