using System.Text.Json;
using SpiritualPivot.Kernel.Analytics;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;

namespace SpiritualPivot.Persistence.Analytics;

/// <summary>产能记录的一行，各列都相同才算相等。</summary>
internal sealed record ProductionRow
{
    public string RecordId { get; init; } = "";
    public string ProjectId { get; init; } = "";
    public string ProjectName { get; init; } = "";
    public long IsSimulated { get; init; }
    public string NodeId { get; init; } = "";
    public string PositionPath { get; init; } = "";
    public string? ControlGroupId { get; init; }
    public string? ControlGroupPath { get; init; }
    public string BarcodesJson { get; init; } = "";
    public string RecipeName { get; init; } = "";
    public string? ProductModel { get; init; }
    public long Outcome { get; init; }
    public long StartedAtUtc { get; init; }
    public long EndedAtUtc { get; init; }
    public long? ViolationQuantity { get; init; }
    public double? ViolationValue { get; init; }
    public double? ViolationMin { get; init; }
    public double? ViolationMax { get; init; }
    public string? ViolationChannelId { get; init; }
    public long? ViolationAtUtc { get; init; }
    public string? ViolationStage { get; init; }
    public string? EndReason { get; init; }

    public static ProductionRow From(ProductionRecord record) => new()
    {
        RecordId = record.RecordId.ToString("D"),
        ProjectId = record.ProjectId.ToString("D"),
        ProjectName = record.ProjectName,
        IsSimulated = record.IsSimulated ? 1 : 0,
        NodeId = record.NodeId.ToString("D"),
        PositionPath = record.PositionPath,
        ControlGroupId = record.ControlGroupId?.ToString("D"),
        ControlGroupPath = record.ControlGroupPath,
        BarcodesJson = JsonSerializer.Serialize(record.Barcodes),
        RecipeName = record.RecipeName,
        ProductModel = record.ProductModel,
        Outcome = CodeOf(record.Outcome),
        StartedAtUtc = record.StartedAt.UtcTicks,
        EndedAtUtc = record.EndedAt.UtcTicks,
        ViolationQuantity = (long?)record.Violation?.Quantity,
        ViolationValue = record.Violation?.MeasuredValue,
        ViolationMin = record.Violation?.MinLimit,
        ViolationMax = record.Violation?.MaxLimit,
        ViolationChannelId = record.Violation?.ChannelId.ToString("D"),
        ViolationAtUtc = record.Violation?.At.UtcTicks,
        ViolationStage = record.Violation?.StageName,
        EndReason = record.EndReason
    };

    public ProductionRecord ToRecord()
    {
        try
        {
            var isSimulated = IsSimulated switch
            {
                0 => false,
                1 => true,
                _ => throw new FormatException($"非法的仿真标记：{IsSimulated}。")
            };
            var context = new ProductionRunContext(
                Guid.ParseExact(RecordId, "D"), Guid.ParseExact(ProjectId, "D"), ProjectName, isSimulated,
                Guid.ParseExact(NodeId, "D"), PositionPath, RecipeName, ProductModel,
                ControlGroupId is null ? null : Guid.ParseExact(ControlGroupId, "D"), ControlGroupPath);
            return new(context, JsonSerializer.Deserialize<string[]>(BarcodesJson) ?? [], OutcomeOf(Outcome),
                At(StartedAtUtc), At(EndedAtUtc), ToViolation(), EndReason);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or JsonException)
        {
            throw new InvalidDataException($"产能记录 {RecordId} 的内容已损坏。", ex);
        }
    }

    private LimitViolation? ToViolation()
    {
        if (ViolationQuantity is null && ViolationValue is null && ViolationMin is null && ViolationMax is null
            && ViolationChannelId is null && ViolationAtUtc is null && ViolationStage is null)
            return null;
        if (ViolationQuantity is not { } quantity || ViolationValue is not { } value || ViolationChannelId is not { } channel || ViolationAtUtc is not { } at)
            throw new FormatException("超限证据不完整。");
        return new((Quantity)quantity, value, ViolationMin, ViolationMax, Guid.ParseExact(channel, "D"), At(at), ViolationStage);
    }

    private static DateTimeOffset At(long ticks) => new(ticks, TimeSpan.Zero);

    // 存储用的编号固定，不跟随枚举顺序。
    private static long CodeOf(ProductState outcome) => outcome switch
    {
        ProductState.Pass => 1,
        ProductState.Fail => 2,
        ProductState.Aborted => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "不是已结束的测试结论。")
    };

    private static ProductState OutcomeOf(long code) => code switch
    {
        1 => ProductState.Pass,
        2 => ProductState.Fail,
        3 => ProductState.Aborted,
        _ => throw new FormatException($"未知的测试结论编号：{code}。")
    };
}
