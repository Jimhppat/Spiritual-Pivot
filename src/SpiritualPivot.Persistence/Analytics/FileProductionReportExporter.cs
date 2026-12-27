using System.Buffers;
using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using SpiritualPivot.Application.Analytics;

namespace SpiritualPivot.Persistence.Analytics;

/// <summary>产能报表导出为 CSV 或 Excel，原子落盘。</summary>
public sealed class FileProductionReportExporter : IProductionReportExporter
{
    private const string SummarySheet = "汇总";
    private const string DetailSheet = "明细";
    private const int ExcelMaxRows = 1_048_576;
    private const int ExcelMaxText = 32_767;
    private static readonly SearchValues<char> CsvSpecial = SearchValues.Create(",\"\r\n");
    private static readonly SearchValues<char> FormulaStart = SearchValues.Create("=+-@\t\r\n");

    public Task ExportAsync(ProductionReport report, string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var path = Path.GetFullPath(filePath);
        Func<ProductionReport, CancellationToken, byte[]> format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".csv" => FormatCsv,
            ".xlsx" => FormatExcel,
            var other => throw new ArgumentException($"不支持导出为“{other}”，请选择 .csv 或 .xlsx。", nameof(filePath))
        };
        return Task.Run(() =>
        {
            var content = format(report, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            SafeFile.Write(path, content, overwrite: true, label: "产能报表");
        }, cancellationToken);
    }

    private static byte[] FormatCsv(ProductionReport report, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        AppendCsv(text, [[SummarySheet], .. ProductionReportRows.Summary(report), [], [DetailSheet], ProductionReportRows.DetailHeader], cancellationToken);
        AppendCsv(text, ProductionReportRows.Details(report), cancellationToken);
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        return [.. encoding.GetPreamble(), .. encoding.GetBytes(text.ToString())];
    }

    private static void AppendCsv(StringBuilder text, IEnumerable<object?[]> rows, CancellationToken cancellationToken)
    {
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            text.AppendJoin(',', row.Select(CsvCell)).Append("\r\n");
        }
    }

    internal static string CsvCell(object? value)
    {
        if (value is not string text)
        {
            return value switch
            {
                null => "",
                Percent percent => ProductionText.YieldOf(percent.Value),
                DateTime time => time.ToString(ProductionText.TimeFormat, CultureInfo.InvariantCulture),
                IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
                _ => throw new ArgumentException($"不支持的单元格类型：{value.GetType().Name}。", nameof(value))
            };
        }

        // 加单引号，避免被表格软件当成公式执行。
        if (NeedsFormulaGuard(text)) text = "'" + text;
        return text.AsSpan().ContainsAny(CsvSpecial) ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }

    private static bool NeedsFormulaGuard(string text)
    {
        if (text.Length == 0) return false;
        if (FormulaStart.Contains(text[0])) return true;
        var trimmed = text.AsSpan().TrimStart();
        return !trimmed.IsEmpty && FormulaStart.Contains(trimmed[0]);
    }

    private static byte[] FormatExcel(ProductionReport report, CancellationToken cancellationToken)
    {
        // 明细加上表头不能超过工作表行数。
        if (report.Records.Count >= ExcelMaxRows)
            throw new InvalidOperationException($"共 {report.Records.Count} 条记录，超出 Excel 行数上限。请缩小日期范围，或导出为 CSV。");

        using var book = new XLWorkbook();
        var summary = book.AddWorksheet(SummarySheet);
        FillExcel(summary, ProductionReportRows.Summary(report), cancellationToken);
        summary.Columns(1, 2).Width = 30;
        summary.Columns(3, 8).Width = 12;

        var details = book.AddWorksheet(DetailSheet);
        FillExcel(details, ProductionReportRows.Details(report).Prepend(ProductionReportRows.DetailHeader), cancellationToken);
        details.Columns(1, ProductionReportRows.DetailHeader.Length).Width = 20;
        var header = details.Range(1, 1, 1, ProductionReportRows.DetailHeader.Length).Style;
        header.Font.Bold = true;
        header.Fill.BackgroundColor = XLColor.FromHtml("#D9FF00");
        details.SheetView.FreezeRows(1);

        using var content = new MemoryStream();
        book.SaveAs(content);
        return content.ToArray();
    }

    private static void FillExcel(IXLWorksheet sheet, IEnumerable<object?[]> rows, CancellationToken cancellationToken)
    {
        var number = 0;
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++number > ExcelMaxRows)
                throw new InvalidOperationException("报表内容超出 Excel 行数上限。请缩小日期范围，或导出为 CSV。");
            for (var column = 0; column < row.Length; column++)
                if (row[column] is { } value) SetCell(sheet.Cell(number, column + 1), value);
        }
    }

    private static void SetCell(IXLCell cell, object value)
    {
        switch (value)
        {
            case string text:
                if (text.Length > ExcelMaxText)
                    throw new InvalidOperationException($"有一项内容超过 Excel 单元格上限 {ExcelMaxText} 字，请导出为 CSV。");
                cell.Style.NumberFormat.Format = "@";
                // 开头的单引号会被去掉并标为文本，原文不变。
                cell.Value = "'" + text;
                break;
            case Percent percent:
                cell.Style.NumberFormat.Format = "0.00%";
                cell.Value = percent.Value;
                break;
            case DateTime time:
                cell.Style.NumberFormat.Format = "yyyy-mm-dd hh:mm:ss";
                cell.Value = time;
                break;
            default:
                cell.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                break;
        }
    }
}
