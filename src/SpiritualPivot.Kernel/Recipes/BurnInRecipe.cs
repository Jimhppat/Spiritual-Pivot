using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Kernel.Recipes;

/// <summary>老化测试配方：适用产品和步骤编排。</summary>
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

    /// <summary>步骤编排，还没有编辑时为空；是否有错误要对照功能库检查。</summary>
    public StepPlan? Plan { get; init; }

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
