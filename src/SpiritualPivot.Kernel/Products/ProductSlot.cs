using System.Collections.Immutable;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Scanning;

namespace SpiritualPivot.Kernel.Products;

/// <summary>产品位状态，描述占用、测试与设备情况。</summary>
public enum ProductPositionState
{
    /// <summary>空位，等待扫齐条码。</summary>
    Idle,

    /// <summary>产品已识别，等待开始测试。</summary>
    Standby,

    /// <summary>测试未结束，产品可能已判不良。</summary>
    Testing,

    /// <summary>测试已结束，等待取下产品。</summary>
    Completed,

    /// <summary>已确认故障，须人工恢复。</summary>
    Fault
}

/// <summary>产品状态，描述测试进度与质量结论。</summary>
public enum ProductState
{
    Pending,
    Testing,

    /// <summary>有有效测量且全程合格。</summary>
    Pass,

    /// <summary>超限已达到防抖次数，不可撤销。</summary>
    Fail,

    /// <summary>测试已结束，但没有质量结论。</summary>
    Aborted
}

/// <summary>单个通道的防抖进度，各通道互不影响。</summary>
internal readonly record struct ChannelFailProgress(DateTimeOffset LastSeenAt, DateTimeOffset? StreakStartedAt, int CompletedCount)
{
    // 采样间隔再长，一次也只记一轮。
    internal ChannelFailProgress Violate(DateTimeOffset at, TimeSpan duration) =>
        StreakStartedAt is not { } start ? this with { StreakStartedAt = at }
        : at - start < duration ? this
        : this with { StreakStartedAt = at, CompletedCount = CompletedCount + 1 };
}

/// <summary>产品在产品位上的一次测试记录。</summary>
public sealed record ProductRun
{
    internal ProductRun(IReadOnlyList<string> barcodes, DateTimeOffset loadedAt) =>
        (Barcodes, LoadedAt, LastEventAt) = (barcodes, loadedAt, loadedAt);

    /// <summary>本次测试的标识，开始测试前为空。</summary>
    public Guid? RunId { get; internal init; }

    public IReadOnlyList<string> Barcodes { get; }
    public DateTimeOffset LoadedAt { get; }
    public ProductState State { get; internal init; }
    public DateTimeOffset? StartedAt { get; internal init; }
    public DateTimeOffset? EndedAt { get; internal init; }
    public string? RecipeName { get; internal init; }

    /// <summary>开始测试时取定的防抖参数。</summary>
    public FailDebouncePolicy DebouncePolicy { get; internal init; } = FailDebouncePolicy.Default;

    /// <summary>各通道中跑满连续不良时间的最多次数。</summary>
    public int CompletedFailCount { get; internal init; }

    /// <summary>是否有读数和上下限比较过。</summary>
    public bool HasEvaluatedMeasurement { get; internal init; }

    public LimitViolation? Violation { get; internal init; }

    /// <summary>中止、中断或缺少测量的原因。</summary>
    public string? EndReason { get; internal init; }

    internal ImmutableDictionary<Guid, ChannelFailProgress> Progress { get; init; } =
        ImmutableDictionary<Guid, ChannelFailProgress>.Empty;

    internal DateTimeOffset LastEventAt { get; init; }

    // 已判不良的结论不会被结束方式改写。
    internal ProductRun End(ProductState outcome, string? reason, DateTimeOffset at) => this with
    {
        State = State == ProductState.Fail ? ProductState.Fail : outcome,
        EndedAt = at,
        EndReason = reason,
        LastEventAt = at > LastEventAt ? at : LastEventAt
    };
}

/// <summary>产品位与其产品的不可变状态，变更返回新实例。</summary>
public sealed record ProductSlot
{
    public const string NoMeasurementReason = "没有有效测量，无法判定合格。";

    private ProductSlot(Guid nodeId) => NodeId = nodeId;

    public Guid NodeId { get; }
    public ProductRun? Product { get; private init; }
    public string? FaultReason { get; private init; }
    public DateTimeOffset? FaultAt { get; private init; }

    /// <summary>测试已开始且尚未结束。</summary>
    public bool IsTestActive => Product is { StartedAt: not null, EndedAt: null };

    /// <summary>由故障与测试起止推导，不看质量结论。</summary>
    public ProductPositionState State =>
        FaultAt is not null ? ProductPositionState.Fault
        : Product is null ? ProductPositionState.Idle
        : Product.StartedAt is null ? ProductPositionState.Standby
        : Product.EndedAt is null ? ProductPositionState.Testing
        : ProductPositionState.Completed;

    public static ProductSlot Empty(Guid nodeId) =>
        nodeId == Guid.Empty ? throw new ArgumentException("产品位标识不能为空。", nameof(nodeId)) : new(nodeId);

    /// <summary>装入已扫齐条码的产品。</summary>
    public ProductSlot Load(IReadOnlyList<string> barcodes, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(barcodes);
        Require(State == ProductPositionState.Idle, "装入产品");

        var values = barcodes.Select(ScanSession.NormalizeBarcode).ToArray();
        if (values.Length == 0) throw new ArgumentException("产品至少要有一个条码。", nameof(barcodes));
        if (values.Distinct(StringComparer.Ordinal).Count() != values.Length)
            throw new ArgumentException("同一产品的条码不能重复。", nameof(barcodes));
        return this with { Product = new(Array.AsReadOnly(values), at) };
    }

    /// <summary>取下产品，测试未结束时拒绝。</summary>
    public ProductSlot Unload()
    {
        Require(State is ProductPositionState.Standby or ProductPositionState.Completed, "取下产品");
        return this with { Product = null };
    }

    public ProductSlot StartTest(string recipeName, DateTimeOffset at, FailDebouncePolicy? debouncePolicy = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipeName);
        Require(State == ProductPositionState.Standby, "开始测试");
        RequireNotBefore(at, Product!.LoadedAt);
        return this with
        {
            Product = Product with
            {
                RunId = Guid.CreateVersion7(),
                State = ProductState.Testing,
                StartedAt = at,
                LastEventAt = at,
                RecipeName = recipeName.Trim(),
                DebouncePolicy = debouncePolicy ?? FailDebouncePolicy.Default
            }
        };
    }

    /// <summary>按上下限和防抖判定采样，过期的忽略。</summary>
    public ProductSlot EvaluateSample(ChannelSample sample, TestLimitSet limits, string? stageName = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(limits);
        if (Product is not { State: ProductState.Testing } run || sample.At < run.StartedAt) return this;

        var known = run.Progress.TryGetValue(sample.ChannelId, out var progress);
        if (known && sample.At <= progress.LastSeenAt) return this;

        var (evaluated, violation) = limits.Evaluate(sample, stageName);
        progress = progress with { LastSeenAt = sample.At };
        if (violation is not null)
            progress = progress.Violate(sample.At, run.DebouncePolicy.ContinuousFailDuration);
        // 恢复合格或关闭输出只清掉没跑满的这一轮。
        else if (evaluated || sample.OutputOn == false)
            progress = progress with { StreakStartedAt = null };

        var failed = progress.CompletedCount >= run.DebouncePolicy.ContinuousFailCount;
        return this with
        {
            Product = run with
            {
                State = failed ? ProductState.Fail : ProductState.Testing,
                CompletedFailCount = Math.Max(run.CompletedFailCount, progress.CompletedCount),
                HasEvaluatedMeasurement = run.HasEvaluatedMeasurement || evaluated,
                Violation = failed ? violation : null,
                LastEventAt = sample.At > run.LastEventAt ? sample.At : run.LastEventAt,
                Progress = run.Progress.SetItem(sample.ChannelId, progress)
            }
        };
    }

    /// <summary>配方正常跑完，没有有效测量时不判合格。</summary>
    public ProductSlot CompleteTest(DateTimeOffset at)
    {
        var run = RequireActiveRun("完成测试", at);
        return this with
        {
            Product = run.HasEvaluatedMeasurement
                ? run.End(ProductState.Pass, null, at)
                : run.End(ProductState.Aborted, NoMeasurementReason, at)
        };
    }

    /// <summary>测试实际中断，已判不良的保持不良。</summary>
    public ProductSlot AbortTest(string reason, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return this with { Product = RequireActiveRun("中止测试", at).End(ProductState.Aborted, reason.Trim(), at) };
    }

    /// <summary>登记已确认的故障，并结束进行中的测试。</summary>
    public ProductSlot ReportFault(string reason, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        // 重复上报保留最初的原因和时间。
        if (FaultAt is not null) return this;
        if (Product is not null) RequireNotBefore(at, Product.LastEventAt);

        var text = reason.Trim();
        return this with
        {
            FaultReason = text,
            FaultAt = at,
            Product = IsTestActive ? Product!.End(ProductState.Aborted, text, at) : Product
        };
    }

    /// <summary>解除故障，回到产品原本对应的状态。</summary>
    public ProductSlot ClearFault(DateTimeOffset at)
    {
        Require(FaultAt is not null, "解除故障");
        RequireNotBefore(at, FaultAt!.Value);
        return this with { FaultReason = null, FaultAt = null };
    }

    private ProductRun RequireActiveRun(string action, DateTimeOffset at)
    {
        Require(State == ProductPositionState.Testing, action);
        RequireNotBefore(at, Product!.LastEventAt);
        return Product;
    }

    private void Require(bool allowed, string action)
    {
        if (!allowed) throw new InvalidOperationException($"产品位当前为 {State}，不能{action}。");
    }

    private static void RequireNotBefore(DateTimeOffset at, DateTimeOffset previous)
    {
        if (at < previous) throw new ArgumentOutOfRangeException(nameof(at), at, $"时间不能早于上一次变更 {previous:O}。");
    }
}
