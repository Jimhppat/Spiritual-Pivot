using ClosedXML.Excel;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Persistence;

/// <summary>点表的 Excel 读写，没有点位时写出模板。</summary>
public static class PointTableFile
{
    private const string TableSheet = "点表";
    private const string GuideSheet = "填写示例";
    private const int LastInputRow = 5000;
    private const int SharingViolation = 32;
    private const int LockViolation = 33;
    private static readonly (string Name, double Width)[] Columns =
        [("点位", 12), ("名称", 32), ("数据类型", 18), ("读写", 10), ("说明", 44)];

    public static void Write(string path, IReadOnlyList<PlcPoint> points, IReadOnlyList<PointArea> areas)
    {
        using var book = new XLWorkbook();
        var table = AddSheet(book, TableSheet);
        FillRows(table, points);
        var lastRow = Math.Max(LastInputRow, points.Count + 1);
        AddChoices(table.Range(2, 3, lastRow, 3), PointTable.Types.Select(item => item.Text));
        AddChoices(table.Range(2, 4, lastRow, 4), [PointTable.ReadOnly, PointTable.ReadWrite]);
        FillRows(AddSheet(book, GuideSheet), Examples(areas));

        // 先在内存生成，失败时不破坏原文件。
        using var content = new MemoryStream();
        book.SaveAs(content);
        WhenAvailable(path, () => { File.WriteAllBytes(path, content.ToArray()); return true; });
    }

    /// <summary>按表头读取各行，空行跳过，内容不校验。</summary>
    public static IReadOnlyList<PointRow> Read(string path)
    {
        // 允许读取正在 Excel 中打开的文件。
        using var file = WhenAvailable(path, () =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        using var book = Open(file);
        var sheet = book.Worksheets.FirstOrDefault(item => item.Name.Trim() == TableSheet) ?? book.Worksheets.First();
        var headers = sheet.Row(1).CellsUsed().ToLookup(cell => Text(cell), cell => cell.Address.ColumnNumber);
        var missing = Columns.Where(column => !headers.Contains(column.Name)).Select(column => column.Name).ToArray();
        if (missing.Length > 0)
            throw new InvalidDataException($"工作表“{sheet.Name}”第 1 行缺少列：{string.Join("、", missing)}。请使用导出的模板填写。");

        var columns = Columns.Select(column => headers[column.Name].First()).ToArray();
        var rows = new List<PointRow>();
        foreach (var row in sheet.RowsUsed(XLCellsUsedOptions.Contents).Where(row => row.RowNumber() > 1))
        {
            var cells = columns.Select(column => Text(row.Cell(column))).ToArray();
            if (cells.All(text => text.Length == 0)) continue;
            rows.Add(new PointRow(row.RowNumber(), cells[0], cells[1], cells[2], cells[3], cells[4]));
        }

        return rows;
    }

    private static T WhenAvailable<T>(string path, Func<T> action)
    {
        try { return action(); }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is SharingViolation or LockViolation)
        {
            throw new IOException($"文件“{Path.GetFileName(path)}”正被其他程序占用，请关闭后重试。", ex);
        }
    }

    private static XLWorkbook Open(Stream file)
    {
        try { return new XLWorkbook(file); }
        catch (Exception ex) when (ex is not (IOException or UnauthorizedAccessException or OutOfMemoryException))
        {
            throw new InvalidDataException("无法读取表格，文件已损坏、加了密码，或不是 .xlsx 格式。", ex);
        }
    }

    // 公式取 Excel 保存的结果，不重新计算。
    private static string Text(IXLCell cell) => (cell.HasFormula ? cell.CachedValue : cell.Value).ToString().Trim();

    private static IXLWorksheet AddSheet(XLWorkbook book, string name)
    {
        var sheet = book.AddWorksheet(name);
        for (var i = 0; i < Columns.Length; i++)
        {
            var column = sheet.Column(i + 1);
            column.Width = Columns[i].Width;
            column.Style.NumberFormat.Format = "@";
            sheet.Cell(1, i + 1).Value = Columns[i].Name;
        }

        var header = sheet.Range(1, 1, 1, Columns.Length).Style;
        header.Font.Bold = true;
        header.Fill.BackgroundColor = XLColor.FromHtml("#D9FF00");
        header.Border.BottomBorder = XLBorderStyleValues.Medium;
        sheet.SheetView.FreezeRows(1);
        return sheet;
    }

    private static void FillRows(IXLWorksheet sheet, IReadOnlyList<PlcPoint> points)
    {
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            string[] cells = [point.Address, point.Name, PointTable.TextOf(point.Type), PointTable.AccessOf(point), point.Note];
            for (var column = 0; column < cells.Length; column++) sheet.Cell(i + 2, column + 1).Value = cells[column];
        }
    }

    private static void AddChoices(IXLRange range, IEnumerable<string> choices)
    {
        var rule = range.CreateDataValidation();
        rule.List($"\"{string.Join(",", choices)}\"", true);
        rule.ErrorTitle = "内容不对";
        rule.ErrorMessage = "请从下拉列表中选择。";
    }

    private static PlcPoint[] Examples(IReadOnlyList<PointArea> areas) => [.. areas.SelectMany(area =>
    {
        var range = $"可用 {area.Name}0 至 {area.Name}{area.Count - 1}";
        return area.IsBit
            ? new[] { Example(area, 10, "启动", PointType.Bit, true, $"{range}，1 为启动") }
            :
            [
                Example(area, 100, "输出电压", PointType.UInt16, false, $"{range}，单位 0.1 V"),
                Example(area, 102, "设定电流", PointType.Float, true, $"单位 A，占用 {area.Name}102 和 {area.Name}103")
            ];
    })];

    private static PlcPoint Example(PointArea area, int number, string name, PointType type, bool canWrite, string note) =>
        new(Guid.Empty, area.Name, number, name, type, canWrite, note);
}
