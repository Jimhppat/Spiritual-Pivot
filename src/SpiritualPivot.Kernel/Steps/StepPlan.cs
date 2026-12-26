namespace SpiritualPivot.Kernel.Steps;

/// <summary>编排中的一项：步骤或循环。</summary>
public abstract class PlanItem;

/// <summary>流程中带稳定标识的一个步骤。</summary>
public sealed class PlanStep(Guid stepId, string functionCode, bool isEnd = false) : PlanItem
{
    public PlanStep(string functionCode, bool isEnd = false)
        : this(Guid.CreateVersion7(), functionCode, isEnd) { }

    public Guid StepId { get; } = stepId;
    public string FunctionCode { get; } = functionCode;
    public bool IsEnd { get; } = isEnd;
}

/// <summary>把几项重复执行几遍，可以嵌套。</summary>
public sealed class PlanLoop(int count, IReadOnlyList<PlanItem> items) : PlanItem
{
    public int Count { get; } = count;
    public IReadOnlyList<PlanItem> Items { get; } = items;
}

/// <summary>流程暴露给测试配方填写参数的一个步骤。</summary>
public sealed record FlowParameterStep(Guid StepId, string StepNumber, string FunctionCode, string DisplayName);

/// <summary>纯流程结构编排：仅含功能先后、循环与稳定步骤标识。</summary>
public sealed class StepPlan(IReadOnlyList<PlanItem> items)
{
    public IReadOnlyList<PlanItem> Items { get; } = items;

    /// <summary>有没有步骤用到指定功能码。</summary>
    public bool Uses(string functionCode) => Uses(Items, functionCode);

    /// <summary>按显示顺序返回全部可配置参数的步骤。</summary>
    public IReadOnlyList<FlowParameterStep> ParameterSteps() => CollectSteps(_ => true);

    /// <summary>按显示顺序返回仅属于硬件模块的参数步骤（电源/电子负载）。</summary>
    public IReadOnlyList<FlowParameterStep> ModuleParameterSteps() => CollectSteps(code => !FlowFunctions.IsTiming(code));

    /// <summary>按显示顺序返回仅属于时间类的步骤（保持/延时）。</summary>
    public IReadOnlyList<FlowParameterStep> TimingSteps() => CollectSteps(FlowFunctions.IsTiming);

    private IReadOnlyList<FlowParameterStep> CollectSteps(Func<string, bool> include)
    {
        var result = new List<FlowParameterStep>();
        var number = 0;
        Collect(Items);
        return result;

        void Collect(IReadOnlyList<PlanItem> list)
        {
            foreach (var item in list)
            {
                if (item is PlanLoop loop) { Collect(loop.Items); continue; }
                var step = (PlanStep)item;
                number++;
                if (step.IsEnd || StepParameters.Of(step.FunctionCode, isEnd: false).Count == 0 || !include(step.FunctionCode))
                    continue;
                var display = FlowFunctions.Find(step.FunctionCode)?.TextOf(false) ?? step.FunctionCode;
                result.Add(new(step.StepId, $"{number}", step.FunctionCode, display));
            }
        }
    }

    private static bool Uses(IReadOnlyList<PlanItem> items, string functionCode) =>
        items.Any(item => item is PlanLoop loop
            ? Uses(loop.Items, functionCode)
            : string.Equals(((PlanStep)item).FunctionCode, functionCode, StringComparison.Ordinal));
}
