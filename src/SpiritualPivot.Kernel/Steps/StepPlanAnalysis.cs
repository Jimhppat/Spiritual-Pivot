namespace SpiritualPivot.Kernel.Steps;

/// <summary>编排中的一处错误，Item 为出错的步骤或循环。</summary>
public sealed record PlanProblem(PlanItem Item, string Message);

/// <summary>执行到某一项前后，尚未闭合的成对功能码集合。</summary>
public sealed record PlanMoment(PlanItem Item, int Depth, IReadOnlySet<string> Before, IReadOnlySet<string> After);

/// <summary>对照内核内置功能目录检查编排的成对规则。</summary>
public sealed class StepPlanAnalysis
{
    /// <summary>循环最多嵌套层数。</summary>
    public const int MaxDepth = 10;

    private readonly List<PlanProblem> _problems = [];
    private readonly List<PlanMoment> _moments = [];
    private readonly Dictionary<PlanStep, PlanStep> _partners = [];
    private readonly Dictionary<string, PlanStep> _open = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> _seenIds = [];
    private bool _hasHold;

    private StepPlanAnalysis() { }

    public IReadOnlyList<PlanProblem> Problems => _problems;

    /// <summary>按显示顺序，循环排在它的内容前面。</summary>
    public IReadOnlyList<PlanMoment> Moments => _moments;

    /// <summary>成对的两步互相对应，未配对的不列出。</summary>
    public IReadOnlyDictionary<PlanStep, PlanStep> Partners => _partners;

    /// <summary>缺少后一半的步骤，先出现的在前。</summary>
    public IReadOnlyList<PlanStep> Unfinished { get; private set; } = [];

    /// <summary>全部执行完后仍未闭合的功能码。</summary>
    public IReadOnlySet<string> Remaining { get; private set; } = new HashSet<string>(StringComparer.Ordinal);

    public static StepPlanAnalysis Run(StepPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var analysis = new StepPlanAnalysis();
        analysis.Walk(plan.Items, 0);
        analysis.Unfinished = [.. analysis._moments.Select(moment => moment.Item).OfType<PlanStep>()
            .Where(step => step.FunctionCode is not null
                && analysis._open.GetValueOrDefault(FlowFunctions.PairKey(step.FunctionCode, step.Contactor)) == step)];
        foreach (var step in analysis.Unfinished)
            analysis.Add(step, $"缺少“{FlowFunctions.DescribeStep(step.FunctionCode, true, step.Contactor)}”。");
        analysis.Remaining = analysis.Snapshot();
        return analysis;
    }

    private void Walk(IReadOnlyList<PlanItem> items, int depth)
    {
        foreach (var item in items)
        {
            var (index, before) = (_moments.Count, Snapshot());
            _moments.Add(new(item, depth, before, before));
            if (item is PlanLoop loop) WalkLoop(loop, depth, before);
            else Step((PlanStep)item, depth);
            _moments[index] = _moments[index] with { After = Snapshot() };
        }
    }

    private void Step(PlanStep step, int depth)
    {
        if (step.StepId == Guid.Empty) Add(step, "步骤标识不能为空。");
        else if (!_seenIds.Add(step.StepId)) Add(step, "步骤标识重复。");

        if (FlowFunctions.Find(step.FunctionCode) is not { } function)
        {
            Add(step, $"不支持的功能“{step.FunctionCode}”。");
            return;
        }
        if (!function.IsPair)
        {
            if (step.Contactor is not null) Add(step, $"“{function.Name}”不能设置接触器类型。");
            if (step.IsEnd) Add(step, $"“{function.Name}”是单个功能，没有后一半。");
            else if (FlowFunctions.IsTiming(function.Code)) ValidateDelay(step);
            else if (FlowFunctions.IsHold(function.Code)) ValidateHold(step, depth);
            else if (step.Delay is not null) Add(step, $"“{function.Name}”不能设置延时时长。");
            return;
        }

        if (step.Delay is not null) Add(step, $"“{function.TextOf(step.IsEnd)}”不能设置延时时长。");
        if (!FlowFunctions.IsPlc(function.Code) && step.Contactor is not null)
            Add(step, $"“{function.TextOf(step.IsEnd)}”不能设置接触器类型。");
        if (FlowFunctions.IsPlc(function.Code) && step.Contactor is not null && PlcContactorTypes.Find(step.Contactor) is null)
        {
            Add(step, $"不支持的接触器类型“{step.Contactor}”。");
            return;
        }

        var key = FlowFunctions.PairKey(function.Code, step.Contactor);
        var openText = FlowFunctions.DescribeStep(function.Code, false, step.Contactor);
        var closeText = FlowFunctions.DescribeStep(function.Code, true, step.Contactor);
        var isOpen = _open.ContainsKey(key);
        if (!step.IsEnd)
        {
            if (isOpen) Add(step, $"前一次“{openText}”还没有“{closeText}”。");
            else _open[key] = step;
        }
        else if (!isOpen) Add(step, $"前面没有“{openText}”。");
        else
        {
            _open.Remove(key, out var start);
            (_partners[step], _partners[start!]) = (start!, step);
        }
    }

    private void ValidateHold(PlanStep step, int depth)
    {
        if (step.Delay is not null) Add(step, "“保持运行”不能设置延时时长。");
        if (depth > 0) Add(step, "“保持运行”只能放在流程顶层，不能放入循环内。");
        if (_hasHold) Add(step, "每个测试流程最多只能包含一个“保持运行”节点。");
        else _hasHold = true;
    }

    private void ValidateDelay(PlanStep step)
    {
        if (step.Delay is not { } delay)
        {
            Add(step, "请填写延时时长。");
            return;
        }
        var numOk = delay.Duration is { IsNumber: true, IsInvalidNumber: false, Number: { } num }
            && double.IsFinite(num) && num > 0;
        if (!numOk) Add(step, "延时时长须为大于 0 的数值。");

        var unitOk = StepParameters.IsValidDelayUnit(delay.Unit);
        if (!unitOk) Add(step, $"不支持的时间单位“{delay.Unit}”。");

        if (numOk && unitOk && !StepParameters.TryConvertDelaySeconds(delay.Duration, delay.Unit, out _))
            Add(step, "延时时长换算后超出可计算范围。");
    }

    private void WalkLoop(PlanLoop loop, int depth, IReadOnlySet<string> before)
    {
        if (loop.Count < 1) Add(loop, "循环次数应为正整数。");
        if (loop.Items.Count == 0) Add(loop, "循环中没有步骤。");
        if (depth == MaxDepth)
        {
            Add(loop, $"循环嵌套超过 {MaxDepth} 层。");
            return;
        }

        Walk(loop.Items, depth + 1);
        if (loop.Count <= 1) return;
        foreach (var key in before.Union(_open.Keys, StringComparer.Ordinal).ToArray())
        {
            var (wasOpen, isOpen) = (before.Contains(key), _open.ContainsKey(key));
            if (wasOpen == isOpen || !FlowFunctions.TryParsePairKey(key, out var function, out var ct)) continue;
            var openText = FlowFunctions.DescribeStep(function.Code, false, ct?.Code);
            var closeText = FlowFunctions.DescribeStep(function.Code, true, ct?.Code);
            Add(loop, isOpen ? $"循环里“{openText}”后没有“{closeText}”，第二遍会重复。"
                : $"循环里只有“{closeText}”，第二遍时还没有“{openText}”。");
        }
    }

    private HashSet<string> Snapshot() => new(_open.Keys, StringComparer.Ordinal);
    private void Add(PlanItem item, string message) => _problems.Add(new(item, message));
}
