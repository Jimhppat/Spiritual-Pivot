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
    private static readonly Encoding Utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
    private static readonly int[] DetailTextColumns = [1, 2, 3, 6, 7, 8, 9, 10, 11, 12, 13, 17, 19, 20, 21];
    private static readonly int[] DetailTimeColumns = [4, 5, 18];

    public Task ExportAsync(ProductionReport report, string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var path = Path.GetFullPath(filePath);
        Action<ProductionReport, FileStream, CancellationToken> write = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".csv" => WriteCsv,
            ".xlsx" => WriteExcel,
            var other => throw new ArgumentException($"不支持导出为“{other}”，请选择 .csv 或 .xlsx。", nameof(filePath))
        };
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            SafeFile.WriteStream(path, stream => write(report, stream, cancellationToken), overwrite: true, label: "产能报表");
        }, cancellationToken);
    }

    private static void WriteCsv(ProductionReport report, FileStream stream, CancellationToken cancellationToken)
    {
        using var writer = new StreamWriter(stream, Utf8Bom, bufferSize: 16384, leaveOpen: true);
        WriteCsvRows(writer, [[SummarySheet], .. ProductionReportRows.Summary(report), [], [DetailSheet], ProductionReportRows.DetailHeader], cancellationToken);
        WriteCsvRows(writer, ProductionReportRows.Details(report), cancellationToken);
        writer.Flush();
    }

    private static void WriteCsvRows(StreamWriter writer, IEnumerable<object?[]> rows, CancellationToken cancellationToken)
    {
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var i = 0; i < row.Length; i++)
            {
                if (i > 0) writer.Write(',');
                writer.Write(CsvCell(row[i]));
            }
            writer.Write("\r\n");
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

    private static void WriteExcel(ProductionReport report, FileStream stream, CancellationToken cancellationToken)
    {
        // 明细加上表头不能超过工作表行数。
        if (report.Records.Count >= ExcelMaxRows)
            throw new InvalidOperationException($"共 {report.Records.Count} 条记录，超出 Excel 行数上限。请缩小日期范围，或导出为 CSV。");

        using var book = new XLWorkbook();
        var summary = book.AddWorksheet(SummarySheet);
        FillExcel(summary, ProductionReportRows.Summary(report), styleCells: true, cancellationToken);
        summary.Columns(1, 2).Width = 30;
        summary.Columns(3, 8).Width = 12;

        var details = book.AddWorksheet(DetailSheet);
        foreach (var col in DetailTextColumns) details.Column(col).Style.NumberFormat.Format = "@";
        foreach (var col in DetailTimeColumns) details.Column(col).Style.NumberFormat.Format = "yyyy-mm-dd hh:mm:ss";
        FillExcel(details, ProductionReportRows.Details(report).Prepend(ProductionReportRows.DetailHeader), styleCells: false, cancellationToken);
        details.Columns(1, ProductionReportRows.DetailHeader.Length).Width = 20;
        var header = details.Range(1, 1, 1, ProductionReportRows.DetailHeader.Length).Style;
        header.Font.Bold = true;
        header.Fill.BackgroundColor = XLColor.FromHtml("#D9FF00");
        details.SheetView.FreezeRows(1);

        cancellationToken.ThrowIfCancellationRequested();
        book.SaveAs(stream);
    }

    private static void FillExcel(IXLWorksheet sheet, IEnumerable<object?[]> rows, bool styleCells, CancellationToken cancellationToken)
    {
        var number = 0;
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++number > ExcelMaxRows)
                throw new InvalidOperationException("报表内容超出 Excel 行数上限。请缩小日期范围，或导出为 CSV。");
            for (var column = 0; column < row.Length; column++)
                if (row[column] is { } value) SetCell(sheet.Cell(number, column + 1), value, styleCells);
        }
    }

    private static void SetCell(IXLCell cell, object value, bool styleCells)
    {
        switch (value)
        {
            case string text:
                if (text.Length > ExcelMaxText)
                    throw new InvalidOperationException($"有一项内容超过 Excel 单元格上限 {ExcelMaxText} 字，请导出为 CSV。");
                if (styleCells) cell.Style.NumberFormat.Format = "@";
                // 开头的单引号会被去掉并标为文本，原文不变。
                cell.Value = "'" + text;
                break;
            case Percent percent:
                cell.Style.NumberFormat.Format = "0.00%";
                cell.Value = percent.Value;
                break;
            case DateTime time:
                if (styleCells) cell.Style.NumberFormat.Format = "yyyy-mm-dd hh:mm:ss";
                cell.Value = time;
                break;
            default:
                cell.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                break;
        }
    }
}
