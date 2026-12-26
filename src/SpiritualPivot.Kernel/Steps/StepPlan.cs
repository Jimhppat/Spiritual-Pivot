namespace SpiritualPivot.Kernel.Steps;

/// <summary>编排中的一项：步骤或循环。</summary>
public abstract class PlanItem;

/// <summary>执行内核目录中的一个功能，成对功能前后两半各是一步。</summary>
public sealed class PlanStep(string functionCode, bool isEnd = false) : PlanItem
{
    public string FunctionCode { get; } = functionCode;
    public bool IsEnd { get; } = isEnd;
}

/// <summary>把几项重复执行几遍，可以嵌套。</summary>
public sealed class PlanLoop(int count, IReadOnlyList<PlanItem> items) : PlanItem
{
    public int Count { get; } = count;
    public IReadOnlyList<PlanItem> Items { get; } = items;
}

/// <summary>步骤编排：只有做什么和先后，不含时间和参数。</summary>
public sealed class StepPlan(IReadOnlyList<PlanItem> items)
{
    public IReadOnlyList<PlanItem> Items { get; } = items;

    /// <summary>有没有步骤用到指定功能码。</summary>
    public bool Uses(string functionCode) => Uses(Items, functionCode);

    private static bool Uses(IReadOnlyList<PlanItem> items, string functionCode) =>
        items.Any(item => item is PlanLoop loop
            ? Uses(loop.Items, functionCode)
            : string.Equals(((PlanStep)item).FunctionCode, functionCode, StringComparison.Ordinal));
}
