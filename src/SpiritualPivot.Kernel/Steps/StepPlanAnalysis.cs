namespace SpiritualPivot.Kernel.Steps;

/// <summary>编排中的一处错误，Item 为出错的步骤或循环。</summary>
public sealed record PlanProblem(PlanItem Item, string Message);

/// <summary>执行到某一项前后，尚未闭合的成对功能码集合。</summary>
public sealed record PlanMoment(PlanItem Item, int Depth, IReadOnlySet<string> Before, IReadOnlySet<string> After);

/// <summary>对照内核内置功能目录检查编排的成对与互斥规则。</summary>
public sealed class StepPlanAnalysis
{
    /// <summary>循环最多嵌套层数。</summary>
    public const int MaxDepth = 10;

    private readonly List<PlanProblem> _problems = [];
    private readonly List<PlanMoment> _moments = [];
    private readonly Dictionary<PlanStep, PlanStep> _partners = [];
    private readonly Dictionary<string, PlanStep> _open = new(StringComparer.Ordinal);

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
        var analysis = new StepPlanAnalysis();
        analysis.Walk(plan.Items, 0);
        analysis.Unfinished = [.. analysis._moments.Select(moment => moment.Item).OfType<PlanStep>()
            .Where(step => analysis._open.GetValueOrDefault(step.FunctionCode) == step)];
        foreach (var step in analysis.Unfinished)
            analysis.Add(step, $"缺少“{FlowFunctions.Find(step.FunctionCode)!.PairName}”。");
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
            else Step((PlanStep)item);
            _moments[index] = _moments[index] with { After = Snapshot() };
        }
    }

    private void Step(PlanStep step)
    {
        if (FlowFunctions.Find(step.FunctionCode) is not { } function)
        {
            Add(step, $"不支持的功能“{step.FunctionCode}”。");
            return;
        }
        if (!function.IsPair)
        {
            if (step.IsEnd) Add(step, $"“{function.Name}”是单个功能，没有后一半。");
            return;
        }

        var isOpen = _open.ContainsKey(function.Code);
        if (!step.IsEnd)
        {
            if (isOpen) Add(step, $"前一次“{function.Name}”还没有“{function.PairName}”。");
            else if (function.ExclusiveWith is { } otherCode && _open.ContainsKey(otherCode))
            {
                var other = FlowFunctions.Find(otherCode)!;
                Add(step, $"“{other.Name}”尚未“{other.PairName}”，不能同时“{function.Name}”。");
            }
            else _open[function.Code] = step;
        }
        else if (!isOpen) Add(step, $"前面没有“{function.Name}”。");
        else
        {
            _open.Remove(function.Code, out var start);
            (_partners[step], _partners[start!]) = (start!, step);
        }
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
        foreach (var code in before.Union(_open.Keys, StringComparer.Ordinal).ToArray())
        {
            var (wasOpen, isOpen) = (before.Contains(code), _open.ContainsKey(code));
            if (wasOpen == isOpen) continue;
            var function = FlowFunctions.Find(code)!;
            Add(loop, isOpen ? $"循环里“{function.Name}”后没有“{function.PairName}”，第二遍会重复。"
                : $"循环里只有“{function.PairName}”，第二遍时还没有“{function.Name}”。");
        }
    }

    private HashSet<string> Snapshot() => new(_open.Keys, StringComparer.Ordinal);
    private void Add(PlanItem item, string message) => _problems.Add(new(item, message));
}
