using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using Serilog.Events;
using SpiritualPivot.Desktop.Logging;

namespace SpiritualPivot.Desktop.ViewModels;

internal enum LogFilter { All, Error, Warning, Information }

/// <summary>日志页视图模型，按最新在前展示内存日志。</summary>
internal sealed class LogPageViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly LogBuffer _buffer;
    private long _lastSequence;
    private int _refreshPending;
    private volatile bool _disposed;

    internal LogPageViewModel(LogBuffer buffer)
    {
        _buffer = buffer;
        // 日志可能来自任意线程且成批到达，合并为一次界面刷新。
        buffer.Added += OnBufferAdded;
        Refresh();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _buffer.Added -= OnBufferAdded;
    }

    private void OnBufferAdded()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _refreshPending, 1) == 0)
            Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Background);
    }

    public ObservableCollection<LogEntry> Entries { get; } = [];
    public bool HasEntries => Entries.Count > 0;
    public bool HasSelection => Selected is not null;

    public LogEntry? Selected
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            Notify(nameof(Selected), nameof(HasSelection));
        }
    }

    public LogFilter Filter
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            var selected = Selected;
            Entries.Clear();
            _lastSequence = 0;
            Refresh();
            Selected = selected is not null && Entries.Contains(selected) ? selected : null;
            Notify(nameof(Filter), nameof(ShowsAll), nameof(ShowsErrors), nameof(ShowsWarnings), nameof(ShowsInformation));
        }
    }

    public bool ShowsAll => Filter == LogFilter.All;
    public bool ShowsErrors => Filter == LogFilter.Error;
    public bool ShowsWarnings => Filter == LogFilter.Warning;
    public bool ShowsInformation => Filter == LogFilter.Information;

    private void Refresh()
    {
        Volatile.Write(ref _refreshPending, 0);
        if (_disposed) return;
        var (added, oldest) = _buffer.ReadAfter(_lastSequence);
        foreach (var entry in added)
        {
            _lastSequence = entry.Sequence;
            if (Matches(entry)) Entries.Insert(0, entry);
        }
        while (Entries.Count > 0 && Entries[^1].Sequence < oldest) Entries.RemoveAt(Entries.Count - 1);
        Notify(nameof(HasEntries));
    }

    private bool Matches(LogEntry entry) => Filter switch
    {
        LogFilter.Error => entry.IsError,
        LogFilter.Warning => entry.Level == LogEventLevel.Warning,
        LogFilter.Information => entry.Level < LogEventLevel.Warning,
        _ => true
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var property in properties) PropertyChanged?.Invoke(this, new(property));
    }
}
