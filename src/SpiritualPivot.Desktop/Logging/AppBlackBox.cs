using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Persistence.BlackBox;

namespace SpiritualPivot.Desktop.Logging;

/// <summary>桌面端全局黑匣子生命周期与快捷记录入口。</summary>
internal static class AppBlackBox
{
    private static readonly NoOpBlackBox Fallback = new();
    private static BlackBoxEngine? _engine;
    private static IBlackBoxQueryService? _queryService;

    public static IBlackBoxRecorder Recorder => (IBlackBoxRecorder?)_engine ?? Fallback;

    public static IBlackBoxQueryService QueryService => _queryService ?? Fallback;

    public static void Start(string? directory = null)
    {
        if (_engine is not null) return;
        var store = new SqliteBlackBoxStore(directory ?? SqliteBlackBoxStore.DefaultDirectoryPath);
        var engine = new BlackBoxEngine(store);
        _engine = engine;
        _queryService = new BlackBoxQueryService(engine, store, new FileBlackBoxExporter());
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
    }

    public static void SetContext(Guid? projectId, bool isSimulated) => Recorder.SetContext(projectId, isSimulated);

    public static void Stop()
    {
        _queryService = null;
        var engine = Interlocked.Exchange(ref _engine, null);
        if (engine is null) return;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        engine.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (_engine is not { } engine) return;
        var reason = (e.ExceptionObject as Exception)?.Message ?? e.ExceptionObject.ToString() ?? "未知异常";
        engine.Record(BlackBoxCategory.System, BlackBoxSeverity.Critical, "System.UnhandledException",
            $"程序异常退出：{reason}");
        engine.FlushSync(TimeSpan.FromSeconds(1));
    }

    private sealed class NoOpBlackBox : IBlackBoxRecorder, IBlackBoxQueryService
    {
        private long _seq;
        public Guid RunId { get; } = Guid.CreateVersion7();
        public event Action<BlackBoxEvent>? Recorded { add { } remove { } }
        public void SetContext(Guid? projectId, bool isSimulated) { }

        public BlackBoxEvent Record(BlackBoxRecord record) => new(
            Interlocked.Increment(ref _seq), RunId, DateTimeOffset.UtcNow, 0, false, null,
            record.Category, record.Severity, record.Action, record.Summary,
            record.TargetId, record.TargetName, record.DetailJson);

        public IReadOnlyList<BlackBoxEvent> GetRecent() => [];
        public IReadOnlyList<BlackBoxEvent> CaptureTail(int count) => [];
        public IReadOnlyList<BlackBoxEvent> CaptureWindow(long centerSequence, int before, int after) => [];
        public IReadOnlyList<BlackBoxEvent> GetByTarget(Guid targetId) => [];
        public Task<IReadOnlyList<BlackBoxEvent>> QueryHistoryAsync(BlackBoxQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BlackBoxEvent>>([]);
        public Task<BlackBoxExportResult> ExportAsync(IReadOnlyList<BlackBoxEvent> events, string filePath,
            BlackBoxExportFormat format, CancellationToken ct = default) =>
            throw new InvalidOperationException("黑匣子尚未启动。");
        public Task<BlackBoxExportResult> ExportIncidentAsync(long centerSequence, int before, int after,
            string filePath, BlackBoxExportFormat format, CancellationToken ct = default) =>
            throw new InvalidOperationException("黑匣子尚未启动。");
    }
}
