using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using Serilog.Events;
using SpiritualPivot.Desktop.Logging;

namespace SpiritualPivot.Desktop.ViewModels;

internal enum LogFilter { All, Error, Warning, Information }

/// <summary>显示本次运行最近的日志，最新的在最前。历史记录保留在日志文件中。不依赖项目，项目打不开时也能查看。</summary>
internal sealed class LogPageViewModel : INotifyPropertyChanged
{
    private readonly LogBuffer _buffer;
    private long _lastSequence;
    private int _refreshPending;

    internal LogPageViewModel(LogBuffer buffer)
    {
        _buffer = buffer;
        // 日志可能来自任意线程且成批到达，合并为一次界面刷新。
        buffer.Added += () =>
        {
            if (Interlocked.Exchange(ref _refreshPending, 1) == 0)
                Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Background);
        };
        Refresh();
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
