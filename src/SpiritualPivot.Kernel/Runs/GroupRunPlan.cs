using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Kernel.Runs;

/// <summary>运行中的一个通道及其功能。</summary>
public sealed record RunChannel(Guid ChannelId, ChannelFunction Function);

/// <summary>控制组内的一个产品，扫齐条码且有通道才参加。</summary>
public sealed record RunProduct(Guid NodeId, string Path, IReadOnlyList<string> Barcodes, IReadOnlyList<RunChannel> Channels)
{
    public bool IsParticipant => Barcodes.Count > 0 && Channels.Count > 0;
}

/// <summary>参数包中运行要用的设定值和上下限。</summary>
public sealed class RunPack
{
    private static readonly IReadOnlyDictionary<string, StepParamValue> NoValues = new Dictionary<string, StepParamValue>();
    private readonly TestLimitSet? _supplyLimits;
    private readonly TestLimitSet? _loadLimits;

    internal RunPack(RecipeParameterPack pack, FlowParameterStep? supply, FlowParameterStep? load)
    {
        Name = pack.Name;
        (Supply, _supplyLimits) = Read(pack, supply);
        (Load, _loadLimits) = Read(pack, load);
    }

    public string Name { get; }

    /// <summary>上电步骤填写的参数，没填时为空。</summary>
    public IReadOnlyDictionary<string, StepParamValue> Supply { get; }

    /// <summary>拉载步骤填写的参数，没填时为空。</summary>
    public IReadOnlyDictionary<string, StepParamValue> Load { get; }

    /// <summary>通道功能对应的上下限，没有填写时为空。</summary>
    public TestLimitSet? LimitsOf(ChannelFunction function) => function switch
    {
        ChannelFunction.DcSupply => _supplyLimits,
        ChannelFunction.Load => _loadLimits,
        _ => null
    };

    private static (IReadOnlyDictionary<string, StepParamValue> Values, TestLimitSet? Limits) Read(
        RecipeParameterPack pack, FlowParameterStep? step)
    {
        if (step is null || !pack.StepParams.TryGetValue(step.StepId, out var values)) return (NoValues, null);
        try
        {
            var limits = TestLimitSet.FromStep(pack, step);
            return (values, limits.Limits.Count > 0 ? limits : null);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException($"参数包“{pack.Name}”的参数有错误，请先在测试配方中修正。", ex);
        }
    }
}

/// <summary>老化时序中的一段。</summary>
public sealed record RunStage(TimeSpan End, RunPack Pack);

/// <summary>开始自检时取定的配方、产品和通道，之后不再变化。</summary>
public sealed class GroupRunPlan
{
    private const int MaxStages = 100_000;
    private readonly Dictionary<Guid, int> _index;

    private GroupRunPlan(string recipeName, IReadOnlyList<RunStage> stages, IReadOnlyList<RunProduct> products,
        IReadOnlyList<RunChannel> powered, GroupRunTiming timing)
    {
        (RecipeName, Stages, Products, PoweredChannels, Timing) = (recipeName, stages, products, powered, timing);
        _index = products.Index().ToDictionary(static pair => pair.Item.NodeId, static pair => pair.Index);
    }

    public string RecipeName { get; }
    public IReadOnlyList<RunStage> Stages { get; }
    public IReadOnlyList<RunProduct> Products { get; }

    /// <summary>参加产品的通道，加上本组的公共通道。</summary>
    public IReadOnlyList<RunChannel> PoweredChannels { get; }

    public GroupRunTiming Timing { get; }
    public TimeSpan Duration => Stages[^1].End;

    /// <param name="recipe">控制组选定的配方。</param>
    /// <param name="flow">配方绑定的流程，缺失时没有参数。</param>
    /// <param name="products">本组全部产品，按物理顺序。</param>
    /// <param name="shared">不直属产品位的公共通道。</param>
    /// <param name="timing">判定时间，默认按正式规则。</param>
    public static GroupRunPlan Create(BurnInRecipe recipe, TestFlow? flow, IReadOnlyList<RunProduct> products,
        IReadOnlyList<RunChannel> shared, GroupRunTiming? timing = null)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(shared);
        var participants = products.Where(static product => product.IsParticipant).ToArray();
        if (participants.Length == 0)
            throw new InvalidOperationException("没有可以自检的产品。产品位要先扫齐条码，并在“通道映射”页新增通道。");

        return new(recipe.Name, BuildStages(recipe, flow), products,
            [.. participants.SelectMany(static product => product.Channels), .. shared], timing ?? GroupRunTiming.Default);
    }

    /// <summary>产品在 Products 中的位置，不在其中时为空。</summary>
    internal int? IndexOf(Guid nodeId) => _index.TryGetValue(nodeId, out var index) ? index : null;

    /// <summary>已运行时长所在的一段，跑完后为最后一段。</summary>
    public RunPack PackAt(TimeSpan elapsed)
    {
        var (low, high) = (0, Stages.Count - 1);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (elapsed < Stages[middle].End) high = middle;
            else low = middle + 1;
        }
        return Stages[low].Pack;
    }

    private static RunStage[] BuildStages(BurnInRecipe recipe, TestFlow? flow)
    {
        var timeline = RecipeTimeline.Build(flow, recipe.ParameterPacks, recipe.ScheduleGroups, recipe.TotalDuration, MaxStages);
        if (timeline.Stages.Count == 0 || timeline.IsOverflow || timeline.InvalidStageCount > 0 || timeline.TotalDurationSeconds <= 0)
            throw new InvalidOperationException($"配方“{recipe.Name}”没有可运行的时序，请先在测试配方中填写。");
        if (timeline.IsTruncated)
            throw new InvalidOperationException($"配方“{recipe.Name}”的时序超过 {MaxStages} 段，无法运行。");

        // 只取保持运行之前最后一次上电和拉载。
        var steps = flow is null ? [] : new StepPlan(flow.Plan.SplitPhases().Startup).ParameterSteps();
        var supply = steps.LastOrDefault(static step => step.FunctionCode == FlowFunctions.Power.Code);
        var load = steps.LastOrDefault(static step => step.FunctionCode == FlowFunctions.Load.Code);
        var used = timeline.Stages.Select(static stage => stage.PackId).ToHashSet();
        var packs = recipe.ParameterPacks.Where(pack => used.Contains(pack.Id))
            .ToDictionary(static pack => pack.Id, pack => new RunPack(pack, supply, load));
        return [.. timeline.Stages.Select(stage => new RunStage(TimeSpan.FromSeconds(stage.EndSeconds), packs[stage.PackId]))];
    }
}
