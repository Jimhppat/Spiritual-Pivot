using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>黑匣子查看页，最新的记录在最前。</summary>
public sealed class BlackBoxPageViewModel : INotifyPropertyChanged, IDisposable
{
    private const int HistoryLimit = 2000;
    private const int IncidentBefore = 50;
    private const int IncidentAfter = 20;
    private static readonly TimeSpan TypingDelay = TimeSpan.FromMilliseconds(250);
    private readonly IBlackBoxQueryService _service;
    private CancellationTokenSource? _search;
    private long _lastSequence;
    private int _refreshPending;
    private volatile bool _disposed;

    public BlackBoxPageViewModel(IBlackBoxQueryService service)
    {
        _service = service;
        // 记录可能来自任意线程且成批到达，合并为一次刷新。
        service.Recorded += OnServiceRecorded;
        AppendRecent();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _service.Recorded -= OnServiceRecorded;
        _search?.Cancel();
        _search = null;
    }

    private void OnServiceRecorded(BlackBoxEvent _)
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _refreshPending, 1) == 0)
            Dispatcher.UIThread.Post(AppendRecent, DispatcherPriority.Background);
    }

    /// <summary>历史查询失败时通知页面提示。</summary>
    internal event Action<Exception>? SearchFailed;

    public ObservableCollection<BlackBoxRow> Rows { get; private set; } = [];
    public bool HasRows => Rows.Count > 0;
    public bool IsSearching => _search is not null;
    public bool HasSelection => Selected is not null;
    public bool ShowsEmpty => !HasRows && !IsSearching;
    public string Status => IsSearching ? "查询中…"
        : IsHistory && Rows.Count == HistoryLimit ? $"最新 {HistoryLimit} 条，更早的请缩小范围" : $"{Rows.Count} 条";

    public BlackBoxRow? Selected
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            Notify(nameof(Selected), nameof(HasSelection));
        }
    }

    public bool IsCurrent => !IsHistory;
    public bool IsHistory
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(IsHistory), nameof(IsCurrent));
            Reload();
        }
    }

    // 下拉框序号：0 为全部。
    public int SeverityIndex { get; set { if (field != value) { field = value; Reload(); } } }
    public int CategoryIndex { get; set { if (field != value) { field = value; Reload(); } } }
    public int ModeIndex { get; set { if (field != value) { field = value; Reload(); } } }
    public DateTime? FromDate { get; set { if (field != value) { field = value; Reload(); } } } = DateTime.Today;
    public DateTime? ToDate { get; set { if (field != value) { field = value; Reload(); } } } = DateTime.Today;
    public string? Keyword { get; set { if (field != value) { field = value; Reload(TypingDelay); } } }

    /// <summary>按时间先后导出当前列表。</summary>
    internal async Task<int> ExportRowsAsync(string path) =>
        (await _service.ExportAsync([.. Rows.Select(row => row.Event).Reverse()], path, FormatOf(path))).EventCount;

    /// <summary>导出一条记录前后的全部记录，不受筛选影响。</summary>
    internal async Task<int> ExportAroundAsync(BlackBoxRow row, string path)
    {
        var center = row.Event;
        // 本次运行优先取内存，磁盘出故障时也能导出。
        var window = center.RunId == _service.RunId ? _service.CaptureWindow(center.Sequence, IncidentBefore, IncidentAfter) : [];
        if (window.Count == 0)
        {
            var before = await _service.QueryHistoryAsync(new BlackBoxQueryFilter(ToUtc: center.UtcAt, Limit: IncidentBefore + 1, NewestFirst: true));
            var after = await _service.QueryHistoryAsync(new BlackBoxQueryFilter(FromUtc: center.UtcAt, Limit: IncidentAfter + 1));
            window = [.. before.Reverse().Concat(after).DistinctBy(item => (item.RunId, item.Sequence))];
        }

        return (await _service.ExportAsync(window, path, FormatOf(path))).EventCount;
    }

    private static BlackBoxExportFormat FormatOf(string path) =>
        Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase) ? BlackBoxExportFormat.Json : BlackBoxExportFormat.Csv;

    private void Reload(TimeSpan delay = default)
    {
        _search?.Cancel();
        _search = null;
        if (_disposed) return;
        if (IsHistory)
        {
            _ = SearchAsync(delay);
            return;
        }

        _lastSequence = 0;
        Show([]);
        AppendRecent();
    }

    private void AppendRecent()
    {
        Volatile.Write(ref _refreshPending, 0);
        if (_disposed || IsHistory) return;
        var recent = _service.GetRecent();
        if (recent.Count == 0) return;
        foreach (var item in recent)
        {
            if (item.Sequence <= _lastSequence) continue;
            _lastSequence = item.Sequence;
            if (Matches(item)) Rows.Insert(0, new BlackBoxRow(item));
        }

        while (Rows.Count > 0 && Rows[^1].Event.Sequence < recent[0].Sequence) Rows.RemoveAt(Rows.Count - 1);
        NotifyRows();
    }

    private async Task SearchAsync(TimeSpan delay)
    {
        var search = _search = new CancellationTokenSource();
        NotifyRows();
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, search.Token);
            var found = await _service.QueryHistoryAsync(CreateFilter(), search.Token);
            if (!_disposed && _search == search) Show([.. found.Select(item => new BlackBoxRow(item))]);
        }
        catch (OperationCanceledException) when (search.IsCancellationRequested)
        {
            // 条件又变了，由新的查询负责显示。
        }
        catch (Exception ex)
        {
            if (_disposed || _search != search) return;
            Show([]);
            SearchFailed?.Invoke(ex);
        }
        finally
        {
            if (_search == search) _search = null;
            search.Dispose();
            if (!_disposed) NotifyRows();
        }
    }

    private void Show(BlackBoxRow[] rows)
    {
        var selected = Selected?.Event;
        Rows = [.. rows];
        Selected = selected is null ? null : Rows.FirstOrDefault(row => row.Event.RunId == selected.RunId && row.Event.Sequence == selected.Sequence);
        Notify(nameof(Rows));
        NotifyRows();
    }

    private BlackBoxQueryFilter CreateFilter()
    {
        var from = FromDate ?? ToDate ?? DateTime.Today;
        var to = ToDate ?? from;
        if (from > to) (from, to) = (to, from);
        return new BlackBoxQueryFilter(
            FromUtc: new DateTimeOffset(from.Date), ToUtc: new DateTimeOffset(to.Date.AddDays(1)).AddTicks(-1),
            Category: Category, MinSeverity: MinSeverity, IsSimulated: Simulated,
            Limit: HistoryLimit, Keyword: Keyword, NewestFirst: true);
    }

    private BlackBoxCategory? Category => CategoryIndex > 0 ? (BlackBoxCategory)CategoryIndex : null;
    private bool? Simulated => ModeIndex > 0 ? ModeIndex == 2 : null;
    private BlackBoxSeverity? MinSeverity => SeverityIndex switch
    {
        1 => BlackBoxSeverity.Warning,
        2 => BlackBoxSeverity.Fault,
        _ => null
    };

    private bool Matches(BlackBoxEvent item)
    {
        if (Category is { } category && item.Category != category) return false;
        if (MinSeverity is { } severity && item.Severity < severity) return false;
        if (Simulated is { } simulated && item.IsSimulated != simulated) return false;
        if (string.IsNullOrWhiteSpace(Keyword)) return true;
        var keyword = Keyword.Trim();
        return item.Summary.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || item.Action.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || (item.TargetName?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true);
    }

    private void NotifyRows() => Notify(nameof(HasRows), nameof(ShowsEmpty), nameof(IsSearching), nameof(Status));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var property in properties) PropertyChanged?.Invoke(this, new(property));
    }
}
