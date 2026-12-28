namespace SpiritualPivot.Kernel.Steps;

/// <summary>独立复用的测试流程配置：仅定义步骤顺序、循环与步骤标识。</summary>
public sealed record TestFlow
{
    public const int MaxNameLength = 128;

    public TestFlow(Guid id, string name, StepPlan plan)
    {
        Id = id;
        Name = name;
        Plan = plan;
    }

    public Guid Id
    {
        get;
        init => field = value == Guid.Empty
            ? throw new ArgumentException("测试流程标识不能为空。", nameof(Id))
            : value;
    }

    public string Name
    {
        get;
        init => field = Normalize(value);
    } = null!;

    public StepPlan Plan
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(Plan));
    } = null!;

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("流程名称不能为空或纯空白。", nameof(Name));

        var trimmed = value.Trim();
        if (trimmed.Length > MaxNameLength)
            throw new ArgumentException($"流程名称长度不能超过 {MaxNameLength} 个字符。", nameof(Name));

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
                throw new ArgumentException("流程名称不能包含换行或控制字符。", nameof(Name));
        }

        return trimmed;
    }
}
