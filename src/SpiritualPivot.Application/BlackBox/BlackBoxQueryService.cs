using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Application.BlackBox;

/// <summary>统一编排黑匣子内存窗、跨日检索与事故快照导出。</summary>
public sealed class BlackBoxQueryService : IBlackBoxQueryService
{
    private readonly BlackBoxEngine _engine;
    private readonly IBlackBoxQuery _history;
    private readonly IBlackBoxExporter _exporter;

    public BlackBoxQueryService(BlackBoxEngine engine, IBlackBoxQuery history, IBlackBoxExporter exporter)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _exporter = exporter ?? throw new ArgumentNullException(nameof(exporter));
    }

    public Guid RunId => _engine.RunId;

    public event Action<BlackBoxEvent>? Recorded
    {
        add => _engine.Recorded += value;
        remove => _engine.Recorded -= value;
    }

    public IReadOnlyList<BlackBoxEvent> GetRecent() => _engine.GetRecent();

    public IReadOnlyList<BlackBoxEvent> CaptureTail(int count) => _engine.CaptureTail(count);

    public IReadOnlyList<BlackBoxEvent> CaptureWindow(long centerSequence, int before, int after) =>
        _engine.CaptureWindow(centerSequence, before, after);

    public IReadOnlyList<BlackBoxEvent> GetByTarget(Guid targetId) => _engine.GetByTarget(targetId);

    public async Task<IReadOnlyList<BlackBoxEvent>> QueryHistoryAsync(
        BlackBoxQueryFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await _engine.FlushAsync(cancellationToken).ConfigureAwait(false);
        return await _history.QueryAsync(filter, cancellationToken).ConfigureAwait(false);
    }

    public Task<BlackBoxExportResult> ExportAsync(
        IReadOnlyList<BlackBoxEvent> events,
        string filePath,
        BlackBoxExportFormat format,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(events);
        return _exporter.ExportAsync(events, filePath, format, _engine.RunId, cancellationToken);
    }

    public Task<BlackBoxExportResult> ExportIncidentAsync(
        long centerSequence,
        int before,
        int after,
        string filePath,
        BlackBoxExportFormat format,
        CancellationToken cancellationToken = default)
    {
        var window = _engine.CaptureWindow(centerSequence, before, after);
        return _exporter.ExportAsync(window, filePath, format, _engine.RunId, cancellationToken);
    }
}
