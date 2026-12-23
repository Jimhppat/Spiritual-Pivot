using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Kernel.BlackBox;

/// <summary>黑匣子事件大类（枚举值固化用于持久化）。</summary>
public enum BlackBoxCategory
{
    System = 1,
    Project = 2,
    Operation = 3,
    Scan = 4,
    Control = 5,
    Bus = 6
}

/// <summary>黑匣子事件严重级别（枚举值固化）。</summary>
public enum BlackBoxSeverity
{
    Info = 1,
    Warning = 2,
    Fault = 3,
    Critical = 4
}

/// <summary>调用方提交的待记录黑匣子事件内容。</summary>
public sealed record BlackBoxRecord(
    BlackBoxCategory Category,
    BlackBoxSeverity Severity,
    string Action,
    string Summary,
    Guid? TargetId = null,
    string? TargetName = null,
    string? DetailJson = null);

/// <summary>不可变的黑匣子时间线事件。</summary>
public sealed record BlackBoxEvent
{
    public BlackBoxEvent(
        long sequence,
        Guid runId,
        DateTimeOffset utcAt,
        long monoTicks,
        bool isSimulated,
        Guid? projectId,
        BlackBoxCategory category,
        BlackBoxSeverity severity,
        string action,
        string summary,
        Guid? targetId = null,
        string? targetName = null,
        string? detailJson = null)
    {
        if (sequence < 1) throw new ArgumentOutOfRangeException(nameof(sequence), "事件序号必须大于 0。");
        if (!TopologyTree.IsValidNodeId(runId)) throw new ArgumentException("RunId 必须是合法的 UUID v7。", nameof(runId));
        if (!Enum.IsDefined(category)) throw new ArgumentOutOfRangeException(nameof(category), "事件分类非法。");
        if (!Enum.IsDefined(severity)) throw new ArgumentOutOfRangeException(nameof(severity), "事件级别非法。");
        if (string.IsNullOrWhiteSpace(action)) throw new ArgumentException("动作标识不能为空。", nameof(action));
        if (string.IsNullOrWhiteSpace(summary)) throw new ArgumentException("事件摘要不能为空。", nameof(summary));

        Sequence = sequence;
        RunId = runId;
        UtcAt = utcAt.ToUniversalTime();
        MonoTicks = monoTicks;
        IsSimulated = isSimulated;
        ProjectId = projectId;
        Category = category;
        Severity = severity;
        Action = action.Trim();
        Summary = summary.Trim();
        TargetId = targetId;
        TargetName = string.IsNullOrWhiteSpace(targetName) ? null : targetName.Trim();
        DetailJson = string.IsNullOrWhiteSpace(detailJson) ? null : detailJson;
    }

    public long Sequence { get; }
    public Guid RunId { get; }
    public DateTimeOffset UtcAt { get; }
    public long MonoTicks { get; }
    public bool IsSimulated { get; }
    public Guid? ProjectId { get; }
    public BlackBoxCategory Category { get; }
    public BlackBoxSeverity Severity { get; }
    public string Action { get; }
    public string Summary { get; }
    public Guid? TargetId { get; }
    public string? TargetName { get; }
    public string? DetailJson { get; }

    /// <summary>人工操作与故障级别事件须优先保命并立即刷盘。</summary>
    public bool IsPriority => Category == BlackBoxCategory.Operation || Severity >= BlackBoxSeverity.Fault;
}
