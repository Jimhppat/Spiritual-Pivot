using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Scanning;

namespace SpiritualPivot.Kernel.Analytics;

/// <summary>不良读数偏离合格范围的方向。</summary>
public enum FailureDirection
{
    Low = 1,
    High = 2
}

/// <summary>测试开始时取定的归属信息，之后改名不影响。</summary>
public record ProductionRunContext
{
    public ProductionRunContext(
        Guid recordId,
        Guid projectId,
        string projectName,
        bool isSimulated,
        Guid nodeId,
        string positionPath,
        string recipeName,
        string? productModel = null,
        Guid? controlGroupId = null,
        string? controlGroupPath = null)
    {
        RecordId = RequireId(recordId, nameof(recordId));
        ProjectId = RequireId(projectId, nameof(projectId));
        ProjectName = RequireText(projectName, nameof(projectName));
        IsSimulated = isSimulated;
        NodeId = RequireId(nodeId, nameof(nodeId));
        PositionPath = RequireText(positionPath, nameof(positionPath));
        RecipeName = RequireText(recipeName, nameof(recipeName));
        ProductModel = OptionalText(productModel);
        ControlGroupId = controlGroupId is { } id ? RequireId(id, nameof(controlGroupId)) : null;
        ControlGroupPath = OptionalText(controlGroupPath);
        if (ControlGroupId is null != ControlGroupPath is null)
            throw new ArgumentException("控制组标识和路径必须同时填写。", nameof(controlGroupPath));
    }

    /// <summary>与产品的测试标识相同。</summary>
    public Guid RecordId { get; }
    public Guid ProjectId { get; }
    public string ProjectName { get; }
    public bool IsSimulated { get; }
    public Guid NodeId { get; }
    public string PositionPath { get; }
    public string RecipeName { get; }
    public string? ProductModel { get; }
    public Guid? ControlGroupId { get; }
    public string? ControlGroupPath { get; }

    private protected static string? OptionalText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Guid RequireId(Guid value, string name) =>
        value == Guid.Empty ? throw new ArgumentException("标识不能为空。", name) : value;

    private static string RequireText(string? value, string name) =>
        OptionalText(value) ?? throw new ArgumentException("名称不能为空或纯空白。", name);
}

/// <summary>一次已结束测试的不可变产能记录。</summary>
public sealed record ProductionRecord : ProductionRunContext
{
    public ProductionRecord(
        ProductionRunContext context,
        IEnumerable<string> barcodes,
        ProductState outcome,
        DateTimeOffset startedAt,
        DateTimeOffset endedAt,
        LimitViolation? violation = null,
        string? endReason = null) : base(context)
    {
        ArgumentNullException.ThrowIfNull(barcodes);
        var values = barcodes.Select(ScanSession.NormalizeBarcode).ToArray();
        if (values.Length == 0) throw new ArgumentException("产能记录至少要有一个条码。", nameof(barcodes));
        if (values.Length > 1 && values.Distinct(StringComparer.Ordinal).Count() != values.Length)
            throw new ArgumentException("产能记录不能包含重复条码。", nameof(barcodes));
        if (outcome is not (ProductState.Pass or ProductState.Fail or ProductState.Aborted))
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "只能记录已结束的测试。");
        if (endedAt < startedAt)
            throw new ArgumentOutOfRangeException(nameof(endedAt), endedAt, "结束时间不能早于开始时间。");
        if (outcome == ProductState.Fail != violation is not null)
            throw new ArgumentException("不良记录必须有超限证据，其他结论不能有。", nameof(violation));

        (Barcodes, Outcome, StartedAt, EndedAt) = (Array.AsReadOnly(values), outcome, startedAt, endedAt);
        (Violation, EndReason) = (violation, OptionalText(endReason));
        FailureDirection = violation is null ? null : DirectionOf(violation, startedAt, endedAt);
    }

    public IReadOnlyList<string> Barcodes { get; }
    public ProductState Outcome { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset EndedAt { get; }
    public TimeSpan Duration => EndedAt - StartedAt;

    /// <summary>判不良那一刻的完整测量。</summary>
    public LimitViolation? Violation { get; }
    public FailureDirection? FailureDirection { get; }

    /// <summary>中止或故障原因，不影响不良证据。</summary>
    public string? EndReason { get; }

    public bool Equals(ProductionRecord? other) =>
        other is not null
        && base.Equals(other)
        && Outcome == other.Outcome
        && StartedAt == other.StartedAt
        && EndedAt == other.EndedAt
        && Equals(Violation, other.Violation)
        && FailureDirection == other.FailureDirection
        && string.Equals(EndReason, other.EndReason, StringComparison.Ordinal)
        && Barcodes.SequenceEqual(other.Barcodes, StringComparer.Ordinal);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(base.GetHashCode());
        hash.Add(Outcome);
        hash.Add(StartedAt);
        hash.Add(EndedAt);
        hash.Add(Violation);
        hash.Add(FailureDirection);
        hash.Add(EndReason, StringComparer.Ordinal);
        foreach (var barcode in Barcodes) hash.Add(barcode, StringComparer.Ordinal);
        return hash.ToHashCode();
    }

    private static FailureDirection DirectionOf(LimitViolation violation, DateTimeOffset startedAt, DateTimeOffset endedAt)
    {
        if (!Enum.IsDefined(violation.Quantity) || violation.ChannelId == Guid.Empty || !double.IsFinite(violation.MeasuredValue))
            throw new ArgumentException("超限证据缺少有效的物理量、通道或读数。", nameof(violation));
        if (violation.At < startedAt || violation.At > endedAt)
            throw new ArgumentException("超限时间不在测试期间。", nameof(violation));
        if (new QuantityLimit(violation.MinLimit, violation.MaxLimit).Contains(violation.MeasuredValue))
            throw new ArgumentException("超限证据的读数在合格范围内。", nameof(violation));
        return violation.MeasuredValue > violation.MaxLimit ? Analytics.FailureDirection.High : Analytics.FailureDirection.Low;
    }
}
