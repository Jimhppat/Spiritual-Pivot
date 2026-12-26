namespace SpiritualPivot.Kernel.Steps;

/// <summary>单条功能轨道上的一段开启区间。</summary>
public sealed record TimelineSegment(
    double StartSeconds,
    double EndSeconds,
    Guid StartStepId,
    Guid? EndStepId,
    bool IsClosed)
{
    public double DurationSeconds => EndSeconds - StartSeconds;
}

/// <summary>某项成对功能在时间轴上的运行轨道。</summary>
public sealed record TimelineTrack(
    string FunctionCode,
    string Category,
    string Label,
    IReadOnlyList<TimelineSegment> Segments);

/// <summary>时间轴上的一段保持或延时区间。</summary>
public sealed record TimelineWaitSegment(
    Guid StepId,
    string StepNumber,
    double StartSeconds,
    double EndSeconds,
    bool IsUnset)
{
    public double DurationSeconds => EndSeconds - StartSeconds;
}

/// <summary>纯内核多轨时间轴投影：精确总时长与有界可视化展开。</summary>
public sealed class FlowTimeline
{
    public const int DefaultMaxExpandedSegments = 500;
    private const int DepthLimit = StepPlanAnalysis.MaxDepth + 2;

    private FlowTimeline(
        double totalDurationSeconds,
        bool isOverflow,
        bool isTruncated,
        double expandedDurationSeconds,
        int unsetWaitCount,
        IReadOnlyList<TimelineTrack> tracks,
        IReadOnlyList<TimelineWaitSegment> waits)
    {
        TotalDurationSeconds = totalDurationSeconds;
        IsOverflow = isOverflow;
        IsTruncated = isTruncated;
        ExpandedDurationSeconds = expandedDurationSeconds;
        UnsetWaitCount = unsetWaitCount;
        Tracks = tracks;
        Waits = waits;
    }

    public double TotalDurationSeconds { get; }
    public bool IsOverflow { get; }
    public bool IsTruncated { get; }
    public double ExpandedDurationSeconds { get; }
    public int UnsetWaitCount { get; }
    public IReadOnlyList<TimelineTrack> Tracks { get; }
    public IReadOnlyList<TimelineWaitSegment> Waits { get; }
    public bool HasContent => Tracks.Count > 0 || Waits.Count > 0;

    public static FlowTimeline Build(
        StepPlan plan,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> stepParams,
        int maxExpandedSegments = DefaultMaxExpandedSegments)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(stepParams);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxExpandedSegments, 1);

        var scan = ScanPlan(plan, stepParams);
        var expand = ExpandPlan(plan, stepParams, scan, maxExpandedSegments);
        return new FlowTimeline(
            scan.IsOverflow ? 0 : scan.TotalDurationSeconds,
            scan.IsOverflow,
            expand.IsTruncated,
            expand.ExpandedDurationSeconds,
            scan.UnsetWaitIds.Count,
            expand.Tracks,
            expand.Waits);
    }

    private sealed class ScanState
    {
        public Dictionary<PlanStep, string> StepNumbers { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<PlanLoop> ActiveLoops { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<string> UsedPairs { get; } = new(StringComparer.Ordinal);
        public HashSet<Guid> UnsetWaitIds { get; } = [];
        public double TotalDurationSeconds { get; set; }
        public bool IsOverflow { get; set; }
        public int Sequence { get; set; }
    }

    private static ScanState ScanPlan(
        StepPlan plan,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> stepParams)
    {
        var state = new ScanState();
        state.TotalDurationSeconds = ScanItems(plan.Items, 0, state, stepParams, out _);
        return state;
    }

    private static double ScanItems(
        IReadOnlyList<PlanItem> items,
        int depth,
        ScanState state,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> stepParams,
        out bool hasContent)
    {
        hasContent = false;
        if (depth > DepthLimit) return 0;
        var sum = 0d;
        foreach (var item in items)
        {
            if (item is PlanLoop loop)
            {
                var body = ScanItems(loop.Items, depth + 1, state, stepParams, out var bodyActive);
                if (bodyActive) { state.ActiveLoops.Add(loop); hasContent = true; }
                var repeated = body * Math.Max(0, loop.Count);
                sum = AddDuration(sum, repeated, state);
                continue;
            }
            var step = (PlanStep)item;
            state.StepNumbers[step] = $"{++state.Sequence}";
            if (step.FunctionCode == FlowFunctions.Wait.Code && !step.IsEnd)
            {
                hasContent = true;
                if (TryResolveSeconds(step.StepId, stepParams, out var sec)) sum = AddDuration(sum, sec, state);
                else state.UnsetWaitIds.Add(step.StepId);
            }
            else if (FlowFunctions.Find(step.FunctionCode) is { IsPair: true } fn)
            {
                state.UsedPairs.Add(fn.Code);
                hasContent = true;
            }
        }
        return sum;
    }

    private static double AddDuration(double current, double delta, ScanState state)
    {
        var next = current + delta;
        if (double.IsFinite(delta) && double.IsFinite(next)) return next;
        state.IsOverflow = true;
        return 0;
    }

    private sealed class ExpandState(ScanState scan, int maxSegments)
    {
        public Dictionary<string, List<TimelineSegment>> Segments { get; } =
            FlowFunctions.All.Where(fn => fn.IsPair && scan.UsedPairs.Contains(fn.Code))
                .ToDictionary(fn => fn.Code, _ => new List<TimelineSegment>(), StringComparer.Ordinal);
        public Dictionary<string, (double Start, Guid StepId)> Open { get; } = new(StringComparer.Ordinal);
        public List<TimelineWaitSegment> Waits { get; } = [];
        public int MaxSegments { get; } = maxSegments;
        public int MaxOps { get; } = maxSegments > int.MaxValue / 4 ? int.MaxValue : maxSegments * 4;
        public double Cursor { get; set; }
        public int Emitted { get; set; }
        public int VisitedOps { get; set; }
        public bool IsTruncated { get; set; }
    }

    private static (bool IsTruncated, double ExpandedDurationSeconds, IReadOnlyList<TimelineTrack> Tracks, IReadOnlyList<TimelineWaitSegment> Waits)
        ExpandPlan(
            StepPlan plan,
            IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> stepParams,
            ScanState scan,
            int maxSegments)
    {
        var state = new ExpandState(scan, maxSegments);
        WalkExpand(plan.Items, 0, scan, stepParams, state);
        foreach (var (code, started) in state.Open)
            state.Segments[code].Add(new(started.Start, state.Cursor, started.StepId, EndStepId: null, IsClosed: false));

        TimelineTrack[] tracks = [.. FlowFunctions.All
            .Where(fn => fn.IsPair && state.Segments.ContainsKey(fn.Code))
            .Select(fn => new TimelineTrack(fn.Code, fn.Category, fn.Name, state.Segments[fn.Code]))];
        return (state.IsTruncated, state.Cursor, tracks, state.Waits);
    }

    private static void WalkExpand(
        IReadOnlyList<PlanItem> items,
        int depth,
        ScanState scan,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> stepParams,
        ExpandState state)
    {
        if (depth > DepthLimit || state.IsTruncated) return;
        foreach (var item in items)
        {
            if (state.IsTruncated) return;
            if (item is PlanLoop loop)
            {
                if (loop.Count <= 0 || !scan.ActiveLoops.Contains(loop)) continue;
                for (var i = 0; i < loop.Count && !state.IsTruncated; i++)
                    WalkExpand(loop.Items, depth + 1, scan, stepParams, state);
                continue;
            }
            ExpandStep((PlanStep)item, scan, stepParams, state);
        }
    }

    private static void ExpandStep(
        PlanStep step,
        ScanState scan,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> stepParams,
        ExpandState state)
    {
        if (state.Emitted >= state.MaxSegments || ++state.VisitedOps > state.MaxOps)
        {
            state.IsTruncated = true;
            return;
        }
        if (step.FunctionCode == FlowFunctions.Wait.Code && !step.IsEnd)
        {
            var hasDur = TryResolveSeconds(step.StepId, stepParams, out var sec);
            var next = state.Cursor + sec;
            if (!double.IsFinite(next)) { state.IsTruncated = true; return; }
            state.Waits.Add(new(step.StepId, scan.StepNumbers[step], state.Cursor, next, IsUnset: !hasDur));
            state.Emitted++;
            state.Cursor = next;
            return;
        }
        if (FlowFunctions.Find(step.FunctionCode) is not { IsPair: true } fn) return;
        if (!step.IsEnd)
        {
            state.Open.TryAdd(fn.Code, (state.Cursor, step.StepId));
        }
        else if (state.Open.Remove(fn.Code, out var started))
        {
            state.Segments[fn.Code].Add(new(started.Start, state.Cursor, started.StepId, step.StepId, IsClosed: true));
            state.Emitted++;
        }
    }

    private static bool TryResolveSeconds(
        Guid stepId,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> stepParams,
        out double seconds)
    {
        if (stepParams.TryGetValue(stepId, out var map) && StepParameters.TryGetDurationSeconds(map, out seconds))
            return true;
        seconds = 0;
        return false;
    }
}
