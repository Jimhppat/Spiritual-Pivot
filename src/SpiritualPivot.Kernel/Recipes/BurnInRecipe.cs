using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Kernel.Recipes;

/// <summary>配方内可复用的命名参数包，按流程步骤标识保存源/载设定值。</summary>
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

/// <summary>配方时序中的单个运行阶段：引用指定参数包并设定运行时长。</summary>
public sealed record RecipeStage(Guid PackId, StepParamValue Duration, string Unit);

/// <summary>老化测试配方：适用产品、绑定测试流程、模块参数包与时序配置。</summary>
public sealed record BurnInRecipe
{
    public const int MaxNameLength = 128;

    private static readonly IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> EmptyStepTimings =
        new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>();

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

    /// <summary>按流程时间步骤标识索引的时长参数表，独立于参数包。</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> StepTimings
    {
        get;
        init => field = value ?? EmptyStepTimings;
    } = EmptyStepTimings;

    /// <summary>按顺序执行的运行时序阶段列表。</summary>
    public IReadOnlyList<RecipeStage> Stages
    {
        get;
        init => field = value ?? [];
    } = [];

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
