using System.ComponentModel;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Functions;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Runs;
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
    private readonly Func<MonitorScanSource> _captureScans;
    private readonly Func<FailDebouncePolicy> _debounce;
    private readonly Dictionary<Guid, ConsoleRecipeOption> _selectedRecipes = [];
    private IReadOnlyList<ConsoleItemViewModel> _all = [];
    private ILookup<Guid, ConsoleGroupItemViewModel> _groupsByProduct = Array.Empty<ConsoleGroupItemViewModel>().ToLookup(_ => Guid.Empty);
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
        string flowDirectory,
        Func<MonitorScanSource> captureScans,
        Func<FailDebouncePolicy> debounce) =>
        (_run, _connections, _recipeStore, _flowStore, _recipeDirectory, _flowDirectory, _captureScans, _debounce) =
            (run, connections, recipeStore, flowStore, recipeDirectory, flowDirectory, captureScans, debounce);

    /// <summary>重新挂载后触发，参数为是否换了项目或模式。</summary>
    internal event Action<bool>? Attached;

    public string Title { get; private set; } = "控制台";

    /// <summary>当前柜体仍在项目中。</summary>
    internal bool HasCabinet { get; private set; }

    /// <summary>启停点位在前，控制组在后。</summary>
    public IReadOnlyList<ConsoleItemViewModel> Items { get; private set; } = [];
    public bool HasItems => Items.Count > 0;

    /// <summary>配方目录中能读取的全部配方。</summary>
    internal IReadOnlyList<ConsoleRecipeOption> Recipes { get; private set; } = [];

    /// <summary>切换显示的柜体，窗体关闭时传空。</summary>
    internal void ShowCabinet(Guid? cabinetId)
    {
        _cabinetId = cabinetId;
        SyncCabinet();
    }

    /// <summary>产品的状态和配方，没选配方时为空。</summary>
    internal MonitorProductStatus? StatusOf(Guid productId) =>
        ConsoleGroupItemViewModel.OwnerOf(_groupsByProduct[productId])?.StatusOf(productId);

    /// <summary>控制组当前的配方，没有选择时为空。</summary>
    private ConsoleRecipeOption? RecipeOf(Guid groupId) => _selectedRecipes.GetValueOrDefault(groupId);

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
            group.UseRecipe(RecipeOf(group.GroupId));
    }

    /// <summary>给控制组换配方，路径为空时清除。</summary>
    internal void ChooseRecipe(Guid groupId, string? filePath)
    {
        // 弹窗打开期间列表可能已刷新，按标识重新查找。
        var group = _all.OfType<ConsoleGroupItemViewModel>().FirstOrDefault(item => item.GroupId == groupId)
            ?? throw new InvalidOperationException("该控制组已不存在。");
        var chosen = filePath is null ? null
            : FindRecipe(filePath) ?? throw new InvalidOperationException("该配方已不存在，请重新选择。");
        // 运行中会被拒绝，先登记成功再记住选择。
        if (chosen is null) _run.Runner?.Remove(groupId);
        else _run.Runner?.Initialize(_run.Plans.First(plan => plan.GroupId == groupId));
        if (chosen is null) _selectedRecipes.Remove(groupId);
        else _selectedRecipes[groupId] = chosen;
        group.UseRecipe(chosen);

        var summary = group.Recipe is { } recipe
            ? $"选择配方“{recipe.Recipe.Name}”，进入初始化（{group.Products.Count} 个产品）" : "清除配方";
        AppLog.For("控制台").Information("{Group} {Summary}", group.Name, summary);
        AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Group.Recipe",
            $"{group.Name} {summary}", groupId, group.Name);
    }

    /// <summary>重新扫码后，上一轮结果作废。</summary>
    internal void ResetAfterScan(Guid groupId) => _run.Runner?.ResetAfterScan(groupId);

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
        ConsoleGroupItemViewModel[] groups = project is null ? [] : [.. CreateGroups(project)];
        _all = project is null ? [] : [.. CreatePoints(project), .. groups];
        _groupsByProduct = groups.SelectMany(group => group.ProductIds, (group, id) => (group, id)).ToLookup(pair => pair.id, pair => pair.group);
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

            Recipes = [.. _recipeStore.List(_recipeDirectory).Items.Select(doc => new ConsoleRecipeOption(
                doc.FilePath, doc.Recipe, doc.Recipe.FlowId is { } id ? flows.GetValueOrDefault(id) : null))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            AppLog.Failure("控制台", "读取测试配方目录失败", ex);
            Recipes = [];
        }

        foreach (var (groupId, chosen) in _selectedRecipes.ToArray())
        {
            // 运行中的组继续用开始时的配方。
            if (_run.Runner?.Find(groupId) is { IsActive: true }) continue;
            if (FindRecipe(chosen.FilePath) is { } fresh) _selectedRecipes[groupId] = fresh;
            else
            {
                _selectedRecipes.Remove(groupId);
                _run.Runner?.Remove(groupId);
            }
        }
    }

    private ConsoleRecipeOption? FindRecipe(string filePath) =>
        Recipes.FirstOrDefault(recipe => string.Equals(recipe.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

    private IEnumerable<ConsoleGroupItemViewModel> CreateGroups(TopologyProject project)
    {
        var tree = project.SnapshotTree();
        var channels = project.GetChannels().ToLookup(channel => channel.NodeId, channel => new RunChannel(channel.Id, channel.Function));
        foreach (var plan in _run.Plans)
        {
            // 仿真重新开始后，选过配方的组要重新初始化。
            if (RecipeOf(plan.GroupId) is not null && _run.Runner is { } runner && runner.Find(plan.GroupId) is null) runner.Initialize(plan);
            var nodes = plan.Nodes.ToLookup(node => tree.GetNode(node.NodeId).Type == NodeType.ProductPosition);
            yield return new(plan, _run.Runner,
                [.. nodes[true].Select(node => new ConsoleProductViewModel(
                    node.NodeId, node.Path, tree.GetNode(node.NodeId).BarcodeCount, [.. channels[node.NodeId]]))],
                [.. nodes[false].SelectMany(node => channels[node.NodeId])],
                RecipeOf(plan.GroupId), ReadBarcodesAsync, _debounce);
        }
    }

    // 只认最近一次扫码，没扫齐的不算。
    private async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> ReadBarcodesAsync(IReadOnlyDictionary<Guid, int> expected)
    {
        var source = _captureScans();
        var result = await Task.Run(() => MonitorScanLookup.Find(source, expected, CancellationToken.None));
        if (!result.IsComplete) throw new InvalidOperationException("有扫码记录无法读取，不能确定哪些产品参加自检。请稍后再试。");
        return result.Products.Where(pair => pair.Value.ScannedCount == pair.Value.ExpectedCount)
            .ToDictionary(pair => pair.Key, IReadOnlyList<string> (pair) => [.. pair.Value.Slots.OfType<string>()]);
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
