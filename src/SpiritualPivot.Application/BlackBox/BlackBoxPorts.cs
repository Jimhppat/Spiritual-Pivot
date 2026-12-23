using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Application.BlackBox;

/// <summary>黑匣子事件记录与内存窗口查询接口。</summary>
public interface IBlackBoxRecorder
{
    Guid RunId { get; }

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
public sealed record BlackBoxQueryFilter(
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    Guid? ProjectId = null,
    Guid? TargetId = null,
    BlackBoxCategory? Category = null,
    BlackBoxSeverity? MinSeverity = null,
    bool? IsSimulated = null,
    int Limit = 500);

/// <summary>黑匣子历史持久化查询接口。</summary>
public interface IBlackBoxQuery
{
    Task<IReadOnlyList<BlackBoxEvent>> QueryAsync(
        BlackBoxQueryFilter filter, CancellationToken cancellationToken = default);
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
