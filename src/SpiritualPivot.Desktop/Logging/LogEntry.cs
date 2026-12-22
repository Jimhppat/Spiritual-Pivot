using Serilog.Events;

namespace SpiritualPivot.Desktop.Logging;

/// <summary>日志页面显示的一条记录。序号在本次运行内递增，用于增量刷新和淘汰。</summary>
internal sealed record LogEntry(long Sequence, DateTimeOffset Timestamp, LogEventLevel Level, string Source,
    string Message, string? Exception)
{
    public string Time => Timestamp.ToString("MM-dd HH:mm:ss.fff");
    public bool IsError => Level >= LogEventLevel.Error;
    public string LevelText => Level switch
    {
        LogEventLevel.Fatal => "崩溃",
        LogEventLevel.Error => "错误",
        LogEventLevel.Warning => "警告",
        _ => "信息"
    };

    // 底层诊断可能把整段堆栈写进消息，列表只显示首行。
    public string Summary => Message.AsSpan().IndexOfAny('\r', '\n') is var end and >= 0 ? Message[..end] : Message;
    public string Detail => Exception is null ? Message : $"{Message}{Environment.NewLine}{Exception}";
    public string FullText => $"{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{LevelText}] {Source} {Detail}";
}
