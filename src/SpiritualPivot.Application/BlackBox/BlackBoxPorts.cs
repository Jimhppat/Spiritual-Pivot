using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Application.BlackBox;

/// <summary>黑匣子事件记录与内存窗口查询接口。</summary>
public interface IBlackBoxRecorder
{
    Guid RunId { get; }

    /// <summary>新事件写入内存窗后触发。</summary>
    event Action<BlackBoxEvent>? Recorded;

    /// <summary>更新当前关联项目与实机/仿真模式。</summary>
    void SetContext(Guid? projectId, bool isSimulated);

    /// <summary>非阻塞记录一条事件并立即返回。</summary>
    BlackBoxEvent Record(BlackBoxRecord record);

    IReadOnlyList<BlackBoxEvent> GetRecent();
    IReadOnlyList<BlackBoxEvent> CaptureTail(int count);
    IReadOnlyList<BlackBoxEvent> CaptureWindow(long centerSequence, int before, int after);
    IReadOnlyList<BlackBoxEvent> GetByTarget(Guid targetId);
}

/// <summary>黑匣子批量落盘持久化端口。</summary>
public interface IBlackBoxSink : IAsyncDisposable
{
    ValueTask AppendBatchAsync(IReadOnlyList<BlackBoxEvent> events, CancellationToken cancellationToken = default);
}

/// <summary>黑匣子历史检索条件。</summary>
/// <param name="NewestFirst">从最新的开始取，结果也按最新在前。</param>
public sealed record BlackBoxQueryFilter(
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    Guid? ProjectId = null,
    Guid? TargetId = null,
    BlackBoxCategory? Category = null,
    BlackBoxSeverity? MinSeverity = null,
    bool? IsSimulated = null,
    int Limit = 500,
    string? Keyword = null,
    bool NewestFirst = false);

/// <summary>黑匣子历史持久化查询接口。</summary>
public interface IBlackBoxQuery
{
    Task<IReadOnlyList<BlackBoxEvent>> QueryAsync(
        BlackBoxQueryFilter filter, CancellationToken cancellationToken = default);
}

/// <summary>黑匣子快照导出格式。</summary>
public enum BlackBoxExportFormat
{
    Json = 1,
    Csv = 2
}

/// <summary>黑匣子导出结果。</summary>
public sealed record BlackBoxExportResult(
    string FilePath,
    BlackBoxExportFormat Format,
    int EventCount,
    DateTimeOffset ExportedAtUtc);

/// <summary>黑匣子快照文件导出端口。</summary>
public interface IBlackBoxExporter
{
    Task<BlackBoxExportResult> ExportAsync(
        IReadOnlyList<BlackBoxEvent> events,
        string filePath,
        BlackBoxExportFormat format,
        Guid? runId = null,
        CancellationToken cancellationToken = default);
}

/// <summary>面向界面的黑匣子回放、检索与导出统一服务。</summary>
public interface IBlackBoxQueryService
{
    Guid RunId { get; }

    /// <summary>新事件写入内存窗后触发（后台线程）。</summary>
    event Action<BlackBoxEvent>? Recorded;

    IReadOnlyList<BlackBoxEvent> GetRecent();
    IReadOnlyList<BlackBoxEvent> CaptureTail(int count);
    IReadOnlyList<BlackBoxEvent> CaptureWindow(long centerSequence, int before, int after);
    IReadOnlyList<BlackBoxEvent> GetByTarget(Guid targetId);

    /// <summary>先刷空待落盘队列，再按条件跨日检索历史记录。</summary>
    Task<IReadOnlyList<BlackBoxEvent>> QueryHistoryAsync(
        BlackBoxQueryFilter filter, CancellationToken cancellationToken = default);

    /// <summary>将指定事件列表导出为 JSON 或 CSV。</summary>
    Task<BlackBoxExportResult> ExportAsync(
        IReadOnlyList<BlackBoxEvent> events,
        string filePath,
        BlackBoxExportFormat format,
        CancellationToken cancellationToken = default);

    /// <summary>按序号截取事故前后窗口并一键导出。</summary>
    Task<BlackBoxExportResult> ExportIncidentAsync(
        long centerSequence,
        int before,
        int after,
        string filePath,
        BlackBoxExportFormat format,
        CancellationToken cancellationToken = default);
}

/// <summary>简化黑匣子埋点调用的扩展方法。</summary>
public static class BlackBoxRecorderExtensions
{
    public static BlackBoxEvent Record(
        this IBlackBoxRecorder recorder,
        BlackBoxCategory category,
        BlackBoxSeverity severity,
        string action,
        string summary,
        Guid? targetId = null,
        string? targetName = null,
        string? detailJson = null) =>
        recorder.Record(new BlackBoxRecord(category, severity, action, summary, targetId, targetName, detailJson));
}
