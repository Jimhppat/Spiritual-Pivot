namespace SpiritualPivot.Kernel.Steps;

/// <summary>编排中的一项：步骤或循环。</summary>
public abstract class PlanItem;

/// <summary>流程指令间延时步骤的固定延时配置（由工艺师在流程中定义）。</summary>
public sealed record StepDelay(StepParamValue Duration, string Unit)
{
    public static StepDelay Default { get; } = new(StepParamValue.FromNumber(500), "ms");
}

/// <summary>流程中带稳定标识的步骤，可携带延时或接触器类型。</summary>
public sealed class PlanStep(
    Guid stepId, string functionCode, bool isEnd = false, StepDelay? delay = null, string? contactor = null) : PlanItem
{
    public PlanStep(string functionCode, bool isEnd = false, StepDelay? delay = null, string? contactor = null)
        : this(Guid.CreateVersion7(), functionCode, isEnd, delay, contactor) { }

    public Guid StepId { get; } = stepId;
    public string FunctionCode { get; } = functionCode;
    public bool IsEnd { get; } = isEnd;
    public StepDelay? Delay { get; } = delay;
    public string? Contactor { get; } = contactor;
}

/// <summary>把几项重复执行几遍，可以嵌套。</summary>
public sealed class PlanLoop(int count, IReadOnlyList<PlanItem> items) : PlanItem
{
    public int Count { get; } = count;
    public IReadOnlyList<PlanItem> Items { get; } = items;
}

/// <summary>流程暴露给测试配方填写硬件模块参数的一个步骤。</summary>
public sealed record FlowParameterStep(Guid StepId, string StepNumber, string FunctionCode, string DisplayName);

/// <summary>按保持运行锚点拆分的三段流程：启动、驻留、收尾。</summary>
public sealed record FlowPhases(IReadOnlyList<PlanItem> Startup, PlanStep? Hold, IReadOnlyList<PlanItem> Teardown);

/// <summary>纯流程结构编排：含功能先后、循环、稳定步骤标识与流程级延时。</summary>
public sealed class StepPlan(IReadOnlyList<PlanItem> items)
{
    private const int MaxWalkDepth = StepPlanAnalysis.MaxDepth + 2;

    public IReadOnlyList<PlanItem> Items { get; } = items;

    /// <summary>有没有步骤用到指定功能码。</summary>
    public bool Uses(string functionCode) => Uses(Items, functionCode, 0);

    /// <summary>按顶层保持运行锚点拆分为启动段、保持运行节点与收尾段。</summary>
    public FlowPhases SplitPhases()
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i] is PlanStep step && FlowFunctions.IsHold(step.FunctionCode) && !step.IsEnd)
                return new([.. Items.Take(i)], step, [.. Items.Skip(i + 1)]);
        }
        return new(Items, null, []);
    }

    /// <summary>按显示顺序返回暴露给配方的硬件模块参数步骤。</summary>
    public IReadOnlyList<FlowParameterStep> ParameterSteps()
    {
        var result = new List<FlowParameterStep>();
        var number = 0;
        Collect(Items, 0);
        return result;

        void Collect(IReadOnlyList<PlanItem> list, int depth)
        {
            if (depth > MaxWalkDepth) return;
            foreach (var item in list)
            {
                if (item is PlanLoop loop) { Collect(loop.Items, depth + 1); continue; }
                var step = (PlanStep)item;
                number++;
                if (step.IsEnd || FlowFunctions.IsTiming(step.FunctionCode)
                    || StepParameters.Of(step.FunctionCode, isEnd: false).Count == 0)
                    continue;
                var display = FlowFunctions.Find(step.FunctionCode)?.TextOf(false) ?? step.FunctionCode;
                result.Add(new(step.StepId, $"{number}", step.FunctionCode, display));
            }
        }
    }

    /// <summary>按目录顺序返回流程用到的 PLC 接触器类型。</summary>
    public IReadOnlyList<PlcContactorType> UsedPlcContactors()
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        Collect(Items, 0);
        return [.. PlcContactorTypes.All.Where(ct => used.Contains(ct.Code))];

        void Collect(IReadOnlyList<PlanItem> list, int depth)
        {
            if (depth > MaxWalkDepth) return;
            foreach (var item in list)
            {
                if (item is PlanLoop loop) { Collect(loop.Items, depth + 1); continue; }
                var step = (PlanStep)item;
                if (FlowFunctions.IsPlc(step.FunctionCode) && PlcContactorTypes.Resolve(step.Contactor) is { } ct)
                    used.Add(ct.Code);
            }
        }
    }

    private static bool Uses(IReadOnlyList<PlanItem> items, string functionCode, int depth) =>
        depth <= MaxWalkDepth && items.Any(item => item is PlanLoop loop
            ? Uses(loop.Items, functionCode, depth + 1)
            : string.Equals(((PlanStep)item).FunctionCode, functionCode, StringComparison.Ordinal));
}
