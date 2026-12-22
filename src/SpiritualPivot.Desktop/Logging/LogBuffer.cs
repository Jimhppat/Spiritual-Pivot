using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace SpiritualPivot.Desktop.Logging;

/// <summary>保留本次运行最近的日志供页面查看。任意线程都可写入，<see cref="Added"/> 在写入线程触发。</summary>
internal sealed class LogBuffer(int capacity) : ILogEventSink
{
    private static readonly MessageTemplateTextFormatter MessageFormatter = new("{Message:lj}");
    private readonly Lock _gate = new();
    private readonly Queue<LogEntry> _entries = new(capacity);
    private long _sequence;

    public event Action? Added;

    public void Emit(LogEvent logEvent)
    {
        using var message = new StringWriter();
        MessageFormatter.Format(logEvent, message);
        var source = logEvent.Properties.GetValueOrDefault(Constants.SourceContextPropertyName)
            is ScalarValue { Value: string name } ? name : string.Empty;
        lock (_gate)
        {
            if (_entries.Count == capacity) _entries.Dequeue();
            _entries.Enqueue(new(++_sequence, logEvent.Timestamp, logEvent.Level, source,
                message.ToString(), logEvent.Exception?.ToString()));
        }
        Added?.Invoke();
    }

    /// <summary>取得指定序号之后的记录（由旧到新），以及仍保留的最早序号。</summary>
    public (IReadOnlyList<LogEntry> Entries, long Oldest) ReadAfter(long sequence)
    {
        lock (_gate)
            return (_entries.Where(entry => entry.Sequence > sequence).ToArray(), _sequence - _entries.Count + 1);
    }
}
