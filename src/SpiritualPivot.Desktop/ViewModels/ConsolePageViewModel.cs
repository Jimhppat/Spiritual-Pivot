using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Functions;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制台视图模型，按启停点位或控制组操作与扫码。</summary>
public sealed class ConsolePageViewModel : INotifyPropertyChanged
{
    private readonly RunModeSwitch _run;
    private readonly ConnectionPageViewModel _connections;
    private readonly IBurnInRecipeStore _recipeStore;
    private readonly ITestFlowStore _flowStore;
    private readonly Dictionary<Guid, string> _selectedRecipes = [];
    private string _recipeDirectory;
    private string _flowDirectory;
    private TopologyProject? _project;
    private bool _isVisible;

    internal ConsolePageViewModel(
        RunModeSwitch run,
        ConnectionPageViewModel connections,
        IBurnInRecipeStore recipeStore,
        ITestFlowStore flowStore,
        string recipeDirectory,
        string flowDirectory) =>
        (_run, _connections, _recipeStore, _flowStore, _recipeDirectory, _flowDirectory) =
            (run, connections, recipeStore, flowStore, recipeDirectory, flowDirectory);

    public bool HasProject => _project is not null;

    /// <summary>启停点位在前，控制组在后。</summary>
    public IReadOnlyList<ConsoleItemViewModel> Items { get; private set; } = [];
    public bool HasItems => Items.Count > 0;
    public bool ShowEmpty => HasProject && !HasItems;
    public IReadOnlyList<ConsoleRecipeOption> RecipeOptions { get; private set; } = [ConsoleRecipeOption.None];
    public bool CanSelectRecipe => SelectedItem is ConsoleGroupItemViewModel;

    public ConsoleItemViewModel? SelectedItem
    {
        get;
        set
        {
            if (field == value) return;
            field?.Watch(visible: false);
            field = value;
            field?.Watch(_isVisible);
            Notify(nameof(SelectedItem), nameof(CanSelectRecipe), nameof(SelectedRecipe));
        }
    }

    public ConsoleRecipeOption? SelectedRecipe
    {
        get => (SelectedItem as ConsoleGroupItemViewModel)?.SelectedRecipe ?? ConsoleRecipeOption.None;
        set
        {
            if (SelectedItem is not ConsoleGroupItemViewModel group) return;
            var option = value ?? ConsoleRecipeOption.None;
            if (option.FilePath is null) _selectedRecipes.Remove(group.GroupId);
            else _selectedRecipes[group.GroupId] = option.FilePath;
            group.SelectRecipe(option);
            Notify(nameof(SelectedRecipe));
        }
    }

    /// <summary>页面显示时才读取选中的点位。</summary>
    internal void SetVisible(bool visible)
    {
        _isVisible = visible;
        SelectedItem?.Watch(visible);
    }

    internal void SetRecipeDirectories(string recipeDirectory, string flowDirectory)
    {
        (_recipeDirectory, _flowDirectory) = (recipeDirectory, flowDirectory);
        ReloadRecipes();
        foreach (var group in Items.OfType<ConsoleGroupItemViewModel>())
            group.SelectRecipe(FindSavedRecipe(group.GroupId));
        Notify(nameof(SelectedRecipe));
    }

    /// <summary>挂载已保存项目并刷新列表。</summary>
    public void Attach(TopologyProject? project)
    {
        // 切回控制台时保留本项目的选择，切换项目时清空。
        var sameProject = ReferenceEquals(_project, project);
        var selected = sameProject ? SelectedItem?.Key : null;
        if (!sameProject) _selectedRecipes.Clear();
        _project = project;
        if (project is not null) ReloadRecipes();
        foreach (var item in Items) item.Close();
        Items = project is null ? [] : CreateItems(project);
        Notify(nameof(HasProject), nameof(Items), nameof(HasItems), nameof(ShowEmpty));
        SelectedItem = Items.FirstOrDefault(item => item.Key.Equals(selected)) ?? Items.FirstOrDefault();
        Notify(nameof(CanSelectRecipe), nameof(SelectedRecipe));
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

    private void ReloadRecipes()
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
            RecipeOptions = options;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            AppLog.Failure("控制台", "读取测试配方目录失败", ex);
            RecipeOptions = [ConsoleRecipeOption.None];
        }

        PruneMissingSelections();
        Notify(nameof(RecipeOptions));
    }

    private void PruneMissingSelections()
    {
        var validPaths = RecipeOptions.Where(o => o.FilePath is not null)
            .Select(o => o.FilePath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var stale in _selectedRecipes.Where(e => !validPaths.Contains(e.Value)).Select(e => e.Key).ToArray())
            _selectedRecipes.Remove(stale);
    }

    private ConsoleRecipeOption FindSavedRecipe(Guid groupId) =>
        _selectedRecipes.TryGetValue(groupId, out var path)
            ? RecipeOptions.FirstOrDefault(o => string.Equals(o.FilePath, path, StringComparison.OrdinalIgnoreCase))
              ?? ConsoleRecipeOption.None
            : ConsoleRecipeOption.None;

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
                plan, devices, hardware, _run.Runtime, FindSavedRecipe(plan.GroupId)))
        ];
    }

    private IEnumerable<ConsolePointItemViewModel> CreatePoints(TopologyProject project) =>
        FunctionPoints.Of(project, PointFunction.StartStop).Where(item => item.Point.Role == PointRole.None)
            .Select(item => new ConsolePointItemViewModel(item.Device, item.Point, item.Name,
            _run.IsSimulating ? null : StartStop.Open(_connections.PointsFor(item.Device), item.Device, item.Point)));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }
}
