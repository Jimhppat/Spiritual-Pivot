using System.Diagnostics;
using System.Globalization;
using Serilog;
using Serilog.Events;

namespace SpiritualPivot.Desktop.Logging;

/// <summary>
/// 把 Application 与 Persistence 的 <see cref="Trace"/> 诊断转入 Serilog，底层项目无需依赖日志库。
/// 不带级别的输出（如逐次总线读写）按最低级别处理，默认不记录。
/// </summary>
internal sealed class TraceBridge(ILogger logger) : TraceListener
{
    private const string Prefix = "[SpiritualPivot] ";

    public override bool IsThreadSafe => true;

    public override void Write(string? message) => Forward(LogEventLevel.Verbose, message);
    public override void WriteLine(string? message) => Forward(LogEventLevel.Verbose, message);

    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id) =>
        TraceEvent(eventCache, source, eventType, id, string.Empty);

    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id,
        string? format, params object?[]? args) =>
        TraceEvent(eventCache, source, eventType, id,
            args is { Length: > 0 } && format is not null ? string.Format(CultureInfo.CurrentCulture, format, args) : format);

    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id,
        string? message) => Forward(eventType switch
        {
            TraceEventType.Critical => LogEventLevel.Fatal,
            TraceEventType.Error => LogEventLevel.Error,
            TraceEventType.Warning => LogEventLevel.Warning,
            TraceEventType.Information => LogEventLevel.Information,
            _ => LogEventLevel.Verbose
        }, message);

    private void Forward(LogEventLevel level, string? message)
    {
        if (string.IsNullOrWhiteSpace(message) || !logger.IsEnabled(level)) return;
        logger.Write(level, "{Text}", message.StartsWith(Prefix, StringComparison.Ordinal) ? message[Prefix.Length..] : message);
    }
}
