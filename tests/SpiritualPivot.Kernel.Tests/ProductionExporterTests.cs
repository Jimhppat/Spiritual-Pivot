using System.Text;
using ClosedXML.Excel;
using SpiritualPivot.Application.Analytics;
using SpiritualPivot.Kernel.Analytics;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Persistence.Analytics;
using Xunit;
using static SpiritualPivot.Kernel.Tests.ProductionSamples;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>产能报表的 CSV 与 Excel 导出测试。</summary>
public sealed class ProductionExporterTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 12, 27);
    private static readonly TimeZoneInfo China = TimeZoneInfo.CreateCustomTimeZone("测试+8", TimeSpan.FromHours(8), null, null);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SpiritualPivot.ProductionExport.");
    private readonly FileProductionReportExporter _exporter = new();

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public async Task Csv_HasBom_EscapesText_AndKeepsModesApart()
    {
        var path = PathOf("报表.csv");
        await _exporter.ExportAsync(Report(), path);
        var bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);

        var text = Encoding.UTF8.GetString(bytes[3..]);
        var lines = text.Split("\r\n");
        Assert.Equal("汇总", lines[0]);
        Assert.Contains("日期,2026-12-27 至 2026-12-27", lines);
        Assert.Contains("时区,测试+8", lines);
        Assert.Equal(["模式,实机和仿真，分开统计", "模式,实机", "模式,仿真"], lines.Where(line => line.StartsWith("模式,")));
        Assert.Equal(["测试总数,3", "测试总数,1"], lines.Where(line => line.StartsWith("测试总数,")));
        Assert.Equal(["良率,50.00%", "良率,100.00%"], lines.Where(line => line.StartsWith("良率,")));
        Assert.Contains("16:00,3,2,1,1,1,50.00%", lines);
        Assert.Contains("15:00,0,0,0,0,0,—", lines);
        Assert.Contains("电压过高,1,100.00%", lines);

        Assert.Contains(string.Join(',', ProductionReportRows.DetailHeader), lines);
        Assert.Contains("\"00123; 引\"\"号,逗号\n换行\"", text);
        Assert.Contains(",'=1+1,", text);
        Assert.Contains(",电压过高,13,11.4,12.6,V,2026-12-27 15:59:00,满载,", text);
        Assert.Contains(",过温\r\n", text);
    }

    [Fact]
    public async Task Excel_KeepsTextAsText_AndIncludesEveryRecordWithEvidence()
    {
        var path = PathOf("报表.XLSX");
        var report = Report();
        await _exporter.ExportAsync(report, path);
        using var book = new XLWorkbook(path);
        Assert.Equal(["汇总", "明细"], book.Worksheets.Select(sheet => sheet.Name));

        var details = book.Worksheet("明细");
        Assert.Equal(ProductionReportRows.DetailHeader, details.Row(1).CellsUsed().Select(cell => cell.GetString()));
        Assert.Equal(report.Records.Count + 1, details.LastRowUsed()!.RowNumber());
        Assert.Equal(report.Records.Select(record => record.RecordId.ToString("D")), Column("记录编号").Select(cell => cell.GetString()));
        Assert.Equal(report.Records.Select(record => string.Join("; ", record.Barcodes)), Column("条码").Select(cell => cell.GetString()));
        Assert.All(details.CellsUsed(), cell => Assert.False(cell.HasFormula));
        Assert.All(Column("条码"), cell => Assert.Equal(XLDataType.Text, cell.DataType));

        var failed = Column("结论").Single(cell => cell.GetString() == "不良").WorksheetRow();
        Assert.Equal((13d, 11.4, 12.6), (Cell("实测值").GetDouble(), Cell("下限").GetDouble(), Cell("上限").GetDouble()));
        Assert.Equal(new DateTime(2026, 12, 27, 15, 59, 0), Cell("不良时间").GetDateTime());
        Assert.Equal(("满载", "过温", "V"), (Cell("不良阶段").GetString(), Cell("结束原因").GetString(), Cell("单位").GetString()));

        var yields = book.Worksheet("汇总").RowsUsed().Where(row => row.Cell(1).GetString() == "良率").Select(row => row.Cell(2)).ToArray();
        Assert.Equal([0.5, 1], yields.Select(cell => cell.GetDouble()));
        Assert.All(yields, cell => Assert.Equal("0.00%", cell.Style.NumberFormat.Format));

        IXLCell Cell(string name) => failed.Cell(Array.IndexOf(ProductionReportRows.DetailHeader, name) + 1);
        IEnumerable<IXLCell> Column(string name) => Enumerable.Range(2, report.Records.Count)
            .Select(row => details.Cell(row, Array.IndexOf(ProductionReportRows.DetailHeader, name) + 1));
    }

    [Theory]
    [InlineData("a.csv")]
    [InlineData("a.xlsx")]
    public async Task FailedOrCancelledExport_KeepsTheOldFile_AndLeavesNoTemporaryFiles(string name)
    {
        var path = PathOf(name);
        await File.WriteAllTextAsync(path, "旧内容");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _exporter.ExportAsync(Report(), path, new(canceled: true)));
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAsync<IOException>(() => _exporter.ExportAsync(Report(), path));
        Assert.Equal("旧内容", await File.ReadAllTextAsync(path));
        Assert.Single(_directory.GetFiles());

        await _exporter.ExportAsync(Report(), path);
        Assert.NotEqual("旧内容", await File.ReadAllTextAsync(path));
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public async Task UnsupportedFormatOrOversizedCell_IsExplained()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _exporter.ExportAsync(Report(), PathOf("a.pdf")));
        var huge = ProductionReport.Create(new(Day, Day), [Record(ProductState.Pass, T0, barcodes: [new('9', 40000)])], China);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _exporter.ExportAsync(huge, PathOf("a.xlsx")));
        Assert.Contains("CSV", error.Message);
        await _exporter.ExportAsync(huge, PathOf("a.csv"));
        Assert.Equal("a.csv", Assert.Single(_directory.GetFiles()).Name);
    }

    [Fact]
    public void CsvExport_GuardsLeadingWhitespaceAndNewlineFormulas()
    {
        Assert.Equal("' =1+1", FileProductionReportExporter.CsvCell(" =1+1"));
        Assert.Equal("\"'\n=1+1\"", FileProductionReportExporter.CsvCell("\n=1+1"));
        Assert.Equal("'  +2", FileProductionReportExporter.CsvCell("  +2"));
        Assert.Equal("normal", FileProductionReportExporter.CsvCell("normal"));
    }

    [Fact]
    public async Task LatestProjectNameSelectionAndStreamingFormats_PreserveExactParity()
    {
        var lowId = Guid.Parse("01950000-0000-7000-8000-000000000001");
        var highId = Guid.Parse("01950000-0000-7000-8000-000000000002");
        var report = ProductionReport.Create(new(Day, Day, Project),
        [
            Record(ProductState.Pass, T0, Context(id: lowId, projectName: "旧名")),
            Record(ProductState.Pass, T0, Context(id: highId, projectName: "同刻大ID名")),
            Record(ProductState.Fail, T0.AddMinutes(-5), Context(projectName: "更早名"), barcodes: ["=CMD"])
        ], China);
        Assert.Equal("同刻大ID名", report.ProjectName);

        var csvPath = PathOf("stream.csv");
        var xlsxPath = PathOf("stream.xlsx");
        await _exporter.ExportAsync(report, csvPath);
        await _exporter.ExportAsync(report, xlsxPath);

        var csvBytes = await File.ReadAllBytesAsync(csvPath);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, csvBytes[..3]);
        var csvText = Encoding.UTF8.GetString(csvBytes[3..]);
        Assert.Contains("项目,同刻大ID名\r\n", csvText);
        Assert.Contains(",'=CMD,", csvText);

        using var book = new XLWorkbook(xlsxPath);
        var details = book.Worksheet("明细");
        Assert.Equal("@", details.Column(8).Style.NumberFormat.Format);
        Assert.Equal("yyyy-mm-dd hh:mm:ss", details.Column(4).Style.NumberFormat.Format);
        Assert.Equal("=CMD", details.Cell(4, 8).GetString());
        Assert.False(details.Cell(4, 8).HasFormula);
    }

    private string PathOf(string name) => Path.Combine(_directory.FullName, name);

    private static ProductionReport Report() => ProductionReport.Create(new(Day, Day),
    [
        Record(ProductState.Pass, T0, barcodes: ["00123", "引\"号,逗号\n换行"]),
        Record(ProductState.Fail, T0, barcodes: ["=1+1"], endReason: "过温"),
        Record(ProductState.Aborted, T0, barcodes: ["'前撇号", "\u001dGS1"], endReason: "人工停止"),
        Record(ProductState.Pass, T0, Context(simulated: true), barcodes: ["-5"])
    ], China);
}
