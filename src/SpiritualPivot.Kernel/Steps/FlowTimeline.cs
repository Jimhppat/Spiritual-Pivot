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

/// <summary>内核多轨流程时间轴：按步骤固定延时计算总时长。</summary>
public sealed class FlowTimeline
{
    public const int DefaultMaxExpandedSegments = 500;
    private const int DepthLimit = StepPlanAnalysis.MaxDepth + 2;

    private FlowTimeline(
        double totalDurationSeconds, bool isOverflow, bool isTruncated, double expandedDurationSeconds,
        int unsetWaitCount, IReadOnlyList<TimelineTrack> tracks, IReadOnlyList<TimelineWaitSegment> waits) =>
        (TotalDurationSeconds, IsOverflow, IsTruncated, ExpandedDurationSeconds, UnsetWaitCount, Tracks, Waits) =
        (totalDurationSeconds, isOverflow, isTruncated, expandedDurationSeconds, unsetWaitCount, tracks, waits);

    public double TotalDurationSeconds { get; }
    public bool IsOverflow { get; }
    public bool IsTruncated { get; }
    public double ExpandedDurationSeconds { get; }
    public int UnsetWaitCount { get; }
    public IReadOnlyList<TimelineTrack> Tracks { get; }
    public IReadOnlyList<TimelineWaitSegment> Waits { get; }
    public bool HasContent => Tracks.Count > 0 || Waits.Count > 0;

    public static FlowTimeline Build(StepPlan plan, int maxExpandedSegments = DefaultMaxExpandedSegments)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxExpandedSegments, 1);

        var scan = ScanPlan(plan);
        var expand = ExpandPlan(plan, scan, maxExpandedSegments);
        return new(
            scan.IsOverflow ? 0 : scan.TotalDurationSeconds,
            scan.IsOverflow,
            expand.IsTruncated,
            expand.ExpandedDurationSeconds,
            scan.UnsetWaitIds.Count,
            expand.Tracks,
            expand.Waits);
    }

    /// <summary>仅计算流程总延时与溢出标记，不展开轨道分段。</summary>
    public static (double TotalDurationSeconds, bool IsOverflow) MeasureDuration(StepPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var scan = ScanPlan(plan);
        return (scan.IsOverflow ? 0 : scan.TotalDurationSeconds, scan.IsOverflow);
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

    private static ScanState ScanPlan(StepPlan plan)
    {
        var state = new ScanState();
        state.TotalDurationSeconds = ScanItems(plan.Items, 0, state, out _);
        return state;
    }

    private static double ScanItems(IReadOnlyList<PlanItem> items, int depth, ScanState state, out bool hasContent)
    {
        hasContent = false;
        if (depth > DepthLimit) return 0;
        var sum = 0d;
        foreach (var item in items)
        {
            if (item is PlanLoop loop)
            {
                if (loop.Count <= 0) continue;
                var body = ScanItems(loop.Items, depth + 1, state, out var bodyActive);
                if (bodyActive) { state.ActiveLoops.Add(loop); hasContent = true; }
                sum = AddDuration(sum, body * loop.Count, state);
                continue;
            }
            var step = (PlanStep)item;
            state.StepNumbers[step] = $"{++state.Sequence}";
            if (FlowFunctions.IsTiming(step.FunctionCode) && !step.IsEnd)
            {
                hasContent = true;
                if (TryResolveSeconds(step, out var sec)) sum = AddDuration(sum, sec, state);
                else state.UnsetWaitIds.Add(step.StepId);
            }
            else if (TryTrackKey(step) is { } trackKey)
            {
                state.UsedPairs.Add(trackKey);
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
            OrderedTrackDefs(scan.UsedPairs).ToDictionary(t => t.Key, _ => new List<TimelineSegment>(), StringComparer.Ordinal);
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
        ExpandPlan(StepPlan plan, ScanState scan, int maxSegments)
    {
        var state = new ExpandState(scan, maxSegments);
        WalkExpand(plan.Items, 0, scan, state);
        foreach (var (code, started) in state.Open)
            state.Segments[code].Add(new(started.Start, state.Cursor, started.StepId, EndStepId: null, IsClosed: false));

        TimelineTrack[] tracks = [.. OrderedTrackDefs(scan.UsedPairs)
            .Select(t => new TimelineTrack(t.Key, t.Category, t.Label, state.Segments[t.Key]))];
        return (state.IsTruncated, state.Cursor, tracks, state.Waits);
    }

    private static void WalkExpand(IReadOnlyList<PlanItem> items, int depth, ScanState scan, ExpandState state)
    {
        if (depth > DepthLimit || state.IsTruncated) return;
        foreach (var item in items)
        {
            if (state.IsTruncated) return;
            if (item is PlanLoop loop)
            {
                if (loop.Count <= 0 || !scan.ActiveLoops.Contains(loop)) continue;
                for (var i = 0; i < loop.Count && !state.IsTruncated; i++)
                    WalkExpand(loop.Items, depth + 1, scan, state);
                continue;
            }
            ExpandStep((PlanStep)item, scan, state);
        }
    }

    private static void ExpandStep(PlanStep step, ScanState scan, ExpandState state)
    {
        if (++state.VisitedOps > state.MaxOps) { state.IsTruncated = true; return; }
        if (FlowFunctions.IsTiming(step.FunctionCode) && !step.IsEnd)
        {
            if (state.Emitted >= state.MaxSegments) { state.IsTruncated = true; return; }
            var hasDur = TryResolveSeconds(step, out var sec);
            var next = state.Cursor + sec;
            if (!double.IsFinite(next)) { state.IsTruncated = true; return; }
            state.Waits.Add(new(step.StepId, scan.StepNumbers[step], state.Cursor, next, IsUnset: !hasDur));
            state.Emitted++;
            state.Cursor = next;
            return;
        }
        if (TryTrackKey(step) is not { } key) return;
        if (!step.IsEnd) state.Open.TryAdd(key, (state.Cursor, step.StepId));
        else if (state.Open.ContainsKey(key))
        {
            if (state.Emitted >= state.MaxSegments) { state.IsTruncated = true; return; }
            state.Open.Remove(key, out var started);
            state.Segments[key].Add(new(started.Start, state.Cursor, started.StepId, step.StepId, IsClosed: true));
            state.Emitted++;
        }
    }

    private static string? TryTrackKey(PlanStep step)
    {
        if (FlowFunctions.Find(step.FunctionCode) is not { IsPair: true }) return null;
        if (FlowFunctions.IsPlc(step.FunctionCode) && PlcContactorTypes.Resolve(step.Contactor) is null) return null;
        return FlowFunctions.PairKey(step.FunctionCode, step.Contactor);
    }

    private static IEnumerable<(string Key, string Category, string Label)> OrderedTrackDefs(HashSet<string> usedKeys)
    {
        foreach (var fn in FlowFunctions.All.Where(fn => fn.IsPair))
        {
            if (!FlowFunctions.IsPlc(fn.Code))
            {
                if (usedKeys.Contains(fn.Code)) yield return (fn.Code, fn.Category, fn.Name);
                continue;
            }
            foreach (var ct in PlcContactorTypes.All)
            {
                var key = FlowFunctions.PairKey(fn.Code, ct.Code);
                if (usedKeys.Contains(key)) yield return (key, $"PLC·{ct.Label}", ct.Label);
            }
        }
    }

    private static bool TryResolveSeconds(PlanStep step, out double seconds)
    {
        if (step.Delay is { } delay && StepParameters.TryConvertDelaySeconds(delay.Duration, delay.Unit, out seconds))
            return true;
        seconds = 0;
        return false;
    }
}
