using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Runs;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Runs;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制组可以选择的一个测试配方。</summary>
public sealed record ConsoleRecipeOption(string FilePath, BurnInRecipe Recipe, TestFlow? Flow)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Recipe.ProductName)
        ? Recipe.Name : $"{Recipe.Name} · {Recipe.ProductName}";
    public string FlowName => Recipe.FlowId is null ? "未绑定" : Flow?.Name ?? "流程已缺失";

    /// <summary>按流程、参数包与排程算出的总时长。</summary>
    public string DurationText
    {
        get
        {
            var timeline = RecipeTimeline.Build(Flow, Recipe.ParameterPacks, Recipe.ScheduleGroups, Recipe.TotalDuration);
            return timeline.IsOverflow ? "时长溢出"
                : timeline.TotalDurationSeconds > 0 ? StepParameters.FormatDuration(timeline.TotalDurationSeconds) : "未设时长";
        }
    }
}

/// <summary>控制台中的一个控制组，可选配方并运行自检和老化。</summary>
public sealed class ConsoleGroupItemViewModel : ConsoleItemViewModel
{
    /// <summary>按产品位读取已扫齐的条码，输入为应扫数量。</summary>
    internal delegate Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> ReadBarcodes(IReadOnlyDictionary<Guid, int> expected);

    private readonly ControlPlan _plan;
    private readonly GroupRunner? _runner;
    private readonly IReadOnlyList<ConsoleProductViewModel> _products;
    private readonly IReadOnlyList<RunChannel> _shared;
    private readonly ReadBarcodes _readBarcodes;
    private readonly Func<FailDebouncePolicy> _debounce;
    private bool _isStarting;

    /// <param name="runner">仿真运行器，实机时为空。</param>
    /// <param name="products">本组范围内的产品，按物理顺序。</param>
    /// <param name="shared">不直属产品位的公共通道。</param>
    /// <param name="recipe">该组选过的配方，没有时为空。</param>
    internal ConsoleGroupItemViewModel(ControlPlan plan, GroupRunner? runner, IReadOnlyList<ConsoleProductViewModel> products,
        IReadOnlyList<RunChannel> shared, ConsoleRecipeOption? recipe, ReadBarcodes readBarcodes, Func<FailDebouncePolicy> debounce)
        : base(plan.Path, status: "", plan.CabinetIds)
    {
        (_plan, _runner, _products, _shared, Recipe) = (plan, runner, products, shared, recipe);
        (_readBarcodes, _debounce) = (readBarcodes, debounce);
        Refresh();
    }

    public Guid GroupId => _plan.GroupId;
    public override bool HasRecipe => true;
    public override string RecipeText => Recipe?.DisplayName ?? "选择配方";
    public override string BlockingError => _plan.Conflict ?? Message;
    public ConsoleRecipeOption? Recipe { get; private set; }
    public override IReadOnlyList<ConsoleProductViewModel> Products => Recipe is null ? [] : _products;
    internal IEnumerable<Guid> ProductIds => _products.Select(product => product.NodeId);

    /// <summary>覆盖节点的条码数量之和。</summary>
    public override int BarcodeTotal => _plan.BarcodeTotal;

    public override string? StopConfirmation => Run is { State: GroupRunState.Paused } run
        ? $"还剩 {Format(run.Remaining)} 没有老化，结束后不能继续。" : null;

    private GroupRun? Run => _runner?.Find(GroupId);

    /// <summary>产品以哪个组为准：先看正在运行的，再看最下级的。</summary>
    /// <param name="groups">包含同一产品的组，上级在前。</param>
    internal static ConsoleGroupItemViewModel? OwnerOf(IEnumerable<ConsoleGroupItemViewModel> groups)
    {
        var chosen = groups.Where(group => group.Recipe is not null).ToArray();
        return chosen.FirstOrDefault(group => group.Run is { IsActive: true }) ?? chosen.LastOrDefault();
    }

    /// <summary>本组产品的当前状态，没选配方时为空。</summary>
    internal MonitorProductStatus? StatusOf(Guid productId) =>
        Recipe is null ? null : new(Run?.StateOf(productId) ?? RunProductState.Initializing, Recipe);

    /// <summary>上一次异常断电的原因。</summary>
    private string Message
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(BlockingError), nameof(HasBlockingError));
        }
    } = "";

    /// <summary>换配方，为空时清除，不校验硬件。</summary>
    internal void UseRecipe(ConsoleRecipeOption? recipe)
    {
        Recipe = recipe;
        Notify(nameof(Recipe), nameof(RecipeText), nameof(Products));
        Refresh();
    }

    /// <summary>按运行器的最新状态更新文字和按钮。</summary>
    internal override void Refresh()
    {
        var run = Run;
        foreach (var product in Products) product.Show(run?.StateOf(product.NodeId) ?? RunProductState.Initializing);
        Message = run?.Message ?? "";
        Show(StatusOf(run), canStart: !_isStarting && _plan.Conflict is null && run is { CanStart: true },
            canStop: run is { IsActive: true }, canChange: !_isStarting && run is not { IsActive: true });
    }

    private string StatusOf(GroupRun? run)
    {
        if (_plan.Conflict is not null) return "范围冲突";
        if (_runner is null) return "";
        if (run is null) return "仿真 · 未选配方";
        var remaining = run.State is GroupRunState.Aging or GroupRunState.Paused ? $" {Format(run.Remaining)}" : "";
        return $"仿真 · {GroupRunText.Of(run.State)}{remaining}";
    }

    // 剩余时间不足一秒也算一秒，避免提前显示零。
    private static string Format(TimeSpan time)
    {
        var seconds = (long)Math.Ceiling(Math.Max(0, time.TotalSeconds));
        return $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}";
    }

    /// <summary>等待自检时开始自检，其余时候开始或继续老化。</summary>
    internal override async Task<string?> StartAsync()
    {
        if (_runner is not { } runner) return "控制组目前只能在仿真中启停。";
        if (_isStarting || Recipe is not { } recipe || Run is not { } run) return null;
        if (run.State != GroupRunState.WaitingSelfTest)
        {
            runner.StartAging(GroupId, _debounce());
            Record("Group.Start", run.State == GroupRunState.Paused ? "继续老化" : "开始老化");
            return null;
        }

        _isStarting = true;
        Refresh();
        try
        {
            var expected = _products.Where(product => product.BarcodeCount > 0).ToDictionary(product => product.NodeId, product => product.BarcodeCount);
            var barcodes = await _readBarcodes(expected);
            var plan = GroupRunPlan.Create(recipe.Recipe, recipe.Flow, [.. _products.Select(product =>
                new RunProduct(product.NodeId, product.Path, barcodes.GetValueOrDefault(product.NodeId) ?? [], product.Channels))], _shared);
            runner.StartSelfTest(_plan, plan);
            Record("Group.Start", $"开始自检（{plan.Products.Count(product => product.IsParticipant)} 个产品参加）");
            return null;
        }
        finally
        {
            _isStarting = false;
            Refresh();
        }
    }

    internal override Task<string?> StopAsync()
    {
        if (_runner is not { } runner || Run is not { } run) return Task.FromResult<string?>("控制组没有运行。");
        runner.Stop(GroupId);
        Record("Group.Stop", run.State switch
        {
            GroupRunState.Aging => "暂停老化",
            GroupRunState.Paused => "结束老化",
            _ => "停止自检"
        });
        Refresh();
        return Task.FromResult<string?>(null);
    }

    private void Record(string action, string text)
    {
        AppLog.For("控制台").Information("{Group} 仿真{Action}", Name, text);
        AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, action, $"{Name} 仿真{text}", GroupId, Name);
    }
}
