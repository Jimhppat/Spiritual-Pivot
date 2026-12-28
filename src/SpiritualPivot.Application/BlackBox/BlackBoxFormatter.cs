using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Application.BlackBox;

/// <summary>黑匣子事件的 JSON 与 CSV 文本格式化器。</summary>
public static class BlackBoxFormatter
{
    private static readonly SearchValues<char> CsvSpecial = SearchValues.Create(",\"\r\n");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>格式化为带导出元数据的可读 JSON。</summary>
    public static string FormatJson(
        IReadOnlyList<BlackBoxEvent> events, DateTimeOffset exportedAtUtc, Guid? runId = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        var payload = new
        {
            ExportedAtUtc = exportedAtUtc.ToUniversalTime(),
            RunId = runId,
            EventCount = events.Count,
            Events = events
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    /// <summary>格式化为 RFC 4180 标准 CSV 文本。</summary>
    public static string FormatCsv(IReadOnlyList<BlackBoxEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var sb = new StringBuilder(events.Count * 160 + 128);
        sb.AppendLine("UtcAt,LocalAt,RunId,Sequence,MonoTicks,Mode,Category,Severity,Action,ProjectId,TargetId,TargetName,Summary,DetailJson");
        foreach (var ev in events)
        {
            AppendCsvCell(sb, ev.UtcAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), first: true);
            AppendCsvCell(sb, ev.UtcAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
            AppendCsvCell(sb, ev.RunId.ToString("D"));
            AppendCsvCell(sb, ev.Sequence.ToString(CultureInfo.InvariantCulture));
            AppendCsvCell(sb, ev.MonoTicks.ToString(CultureInfo.InvariantCulture));
            AppendCsvCell(sb, ev.IsSimulated ? "仿真" : "实机");
            AppendCsvCell(sb, ev.Category.ToString());
            AppendCsvCell(sb, ev.Severity.ToString());
            AppendCsvCell(sb, ev.Action);
            AppendCsvCell(sb, ev.ProjectId?.ToString("D") ?? string.Empty);
            AppendCsvCell(sb, ev.TargetId?.ToString("D") ?? string.Empty);
            AppendCsvCell(sb, ev.TargetName ?? string.Empty);
            AppendCsvCell(sb, ev.Summary);
            AppendCsvCell(sb, ev.DetailJson ?? string.Empty);
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static void AppendCsvCell(StringBuilder sb, string value, bool first = false)
    {
        if (!first) sb.Append(',');
        var needsQuotes = value.AsSpan().IndexOfAny(CsvSpecial) >= 0;
        if (!needsQuotes)
        {
            sb.Append(value);
            return;
        }

        sb.Append('"');
        foreach (var ch in value)
        {
            if (ch == '"') sb.Append("\"\"");
            else sb.Append(ch);
        }

        sb.Append('"');
    }
}
