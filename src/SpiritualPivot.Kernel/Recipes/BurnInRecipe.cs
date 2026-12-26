using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Kernel.Recipes;

/// <summary>配方内可复用的命名模块参数包，按流程步骤标识保存源/载设定值。</summary>
public sealed record RecipeParameterPack
{
    public const int MaxNameLength = 64;

    private static readonly IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> EmptyStepParams =
        new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>();

    public RecipeParameterPack(
        Guid id,
        string name,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>? stepParams = null)
    {
        Id = id;
        Name = name;
        StepParams = stepParams ?? EmptyStepParams;
    }

    public Guid Id { get; init; }
    public string Name { get; init; }
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> StepParams { get; init; }
}

/// <summary>带单位的配方时长值，用于时序组总时长与外部配方总时长。</summary>
public sealed record RecipeDuration(StepParamValue Duration, string Unit);

/// <summary>配方时序树中的一项：单个运行阶段或循环容器。</summary>
public abstract record RecipeScheduleItem;

/// <summary>配方时序中的单个运行阶段：引用指定参数包、运行时长与单段重复次数。</summary>
public sealed record RecipeStage(
    Guid PackId,
    StepParamValue Duration,
    string Unit,
    int RepeatCount = 1) : RecipeScheduleItem;

/// <summary>把一段或多段时序打包重复执行，可嵌套。</summary>
public sealed record RecipeStageLoop(
    int Count,
    IReadOnlyList<RecipeScheduleItem> Items) : RecipeScheduleItem;

/// <summary>串行执行的时序组：本组全部完成（或跑满组总时长）后才进入下一组。</summary>
public sealed record RecipeScheduleGroup(
    Guid Id,
    string Name,
    IReadOnlyList<RecipeScheduleItem> Items,
    RecipeDuration? TotalDuration = null)
{
    public const int MaxNameLength = 64;
}

/// <summary>老化测试配方：适用产品、绑定测试流程、模块参数包与串行时序组。</summary>
public sealed record BurnInRecipe
{
    public const int MaxNameLength = 128;

    public BurnInRecipe(string name, string productName)
    {
        Name = name;
        ProductName = productName;
    }

    public string Name
    {
        get;
        init => field = Normalize(value, "配方名称", nameof(Name));
    } = null!;

    public string ProductName
    {
        get;
        init => field = Normalize(value, "产品名称", nameof(ProductName));
    } = null!;

    /// <summary>绑定的测试流程标识，未绑定时为空。</summary>
    public Guid? FlowId
    {
        get;
        init => field = value == Guid.Empty
            ? throw new ArgumentException("测试流程标识不能为空。", nameof(FlowId))
            : value;
    }

    /// <summary>命名模块参数包列表，仅包含电源/电子负载参数。</summary>
    public IReadOnlyList<RecipeParameterPack> ParameterPacks
    {
        get;
        init => field = value ?? [];
    } = [];

    /// <summary>严格按顺序串行执行的时序组列表。</summary>
    public IReadOnlyList<RecipeScheduleGroup> ScheduleGroups
    {
        get;
        init => field = value ?? [];
    } = [];

    /// <summary>可选外部配方总测试时长，设置后全部时序组按大轮回绕直至耗尽。</summary>
    public RecipeDuration? TotalDuration { get; init; }

    private static string Normalize(string? value, string label, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{label}不能为空或纯空白。", paramName);

        var trimmed = value.Trim();
        if (trimmed.Length > MaxNameLength)
            throw new ArgumentException($"{label}长度不能超过 {MaxNameLength} 个字符。", paramName);

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
                throw new ArgumentException($"{label}不能包含换行或控制字符。", paramName);
        }

        return trimmed;
    }
}
