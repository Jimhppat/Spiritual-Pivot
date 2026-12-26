using ClosedXML.Excel;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Drivers;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class PointTableTests : IDisposable
{
    private static readonly PointArea[] Areas = [TestDevices.Words, TestDevices.Bits];
    private static readonly Guid Plc = Guid.CreateVersion7();
    private readonly string _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Points.").FullName;
    private string FilePath => Path.Combine(_directory, "点表.xlsx");
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Excel_RoundTripsEveryType_AndKeepsOrder()
    {
        var points = Sample(Plc);
        PointTableFile.Write(FilePath, points, Areas);
        // 用户常常边开着 Excel 边导入。
        using var opened = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        Assert.Equal(points, Import().Points);
        Assert.Contains("占用", Assert.Throws<IOException>(() => PointTableFile.Write(FilePath, points, Areas)).Message);
    }

    [Fact]
    public void Template_HasChoicesAndValidExamples_ButImportsNothing()
    {
        PointTableFile.Write(FilePath, [], Areas);
        Assert.Empty(PointTableFile.Read(FilePath));
        using var book = new XLWorkbook(FilePath);
        Assert.Equal(["点表", "填写示例"], book.Worksheets.Select(sheet => sheet.Name));
        Assert.Equal(["\"位,16位整数,16位无符号整数,32位整数,浮点\"", "\"只读,读写\"", "\"无,启停,功能设定,温度参数,温度补偿,复位信号\"", "0"],
            book.Worksheet("点表").DataValidations.Select(rule => rule.Value));

        // 示例必须能通过自己的校验。
        book.Worksheet("点表").Delete();
        book.Save();
        var examples = Import();
        Assert.Empty(examples.Errors);
        Assert.Equal([("D100", 0.1m, ""), ("D102", 1, ""), ("D104", 1, "0=关闭;1=110V;2=220V"), ("M10", 1, "0=停止;1=启动")],
            examples.Points.Select(point => (point.Address, point.Scale, point.Presets)));
    }

    [Fact]
    public void HandEditedSheet_AllowsMovedColumnsBlankRowsNumbersAndFormulas()
    {
        Edit(sheet =>
        {
            string[] headers = ["序号", "名称", "点位", "读写", "数据类型", "说明"];
            for (var i = 0; i < headers.Length; i++) sheet.Cell(1, i + 1).Value = headers[i];
            sheet.Cell(4, 1).Value = 1;
            sheet.Cell(4, 2).Value = 25;
            sheet.Cell(4, 3).Value = " d0100 ";
            sheet.Cell(4, 4).FormulaA1 = "\"只\"&\"读\"";
            sheet.Cell(4, 5).Value = "浮点";
        });
        var result = Import();
        Assert.Empty(result.Errors);
        Assert.Equal(new PlcPoint(Plc, "D", 100, "25", PointType.Float, false, ""), Assert.Single(result.Points));
    }

    [Fact]
    public void UnusableFiles_ExplainWhy()
    {
        File.WriteAllText(FilePath, "不是表格");
        Assert.Contains(".xlsx", Assert.Throws<InvalidDataException>(() => PointTableFile.Read(FilePath)).Message);
        File.Delete(FilePath);
        Edit(sheet => { sheet.Cell(1, 1).Value = "点位"; sheet.Cell(1, 2).Value = "名称"; });
        Assert.Contains("缺少列：数据类型、读写、说明", Assert.Throws<InvalidDataException>(() => PointTableFile.Read(FilePath)).Message);
    }

    [Theory]
    [InlineData("", "名", "位", "只读", "缺少点位。")]
    [InlineData("100", "名", "浮点", "只读", "格式不对")]
    [InlineData("D1.5", "名", "浮点", "只读", "格式不对")]
    [InlineData("D99999999999", "名", "浮点", "只读", "格式不对")]
    [InlineData("X1", "名", "位", "只读", "支持的点位区为 D、M")]
    [InlineData("D8000", "名", "16位整数", "只读", "应为 D0 至 D7999")]
    [InlineData("D7999", "名", "浮点", "只读", "应为 D0 至 D7998")]
    [InlineData("M1", "名", "16位整数", "只读", "只能是“位”")]
    [InlineData("D1", "名", "位", "只读", "不能是“位”")]
    [InlineData("D1", " ", "浮点", "只读", "缺少名称。")]
    [InlineData("D1", "名", "REAL", "只读", "数据类型“REAL”不对")]
    [InlineData("D1", "名", "浮点", "", "缺少读写")]
    public void WrongRow_IsReportedWithItsRowNumber(string address, string name, string type, string access, string reason)
    {
        var result = PointTable.Parse(Plc, [new(8, address, name, type, access, "")], Areas);
        Assert.Empty(result.Points);
        var error = Assert.Single(result.Errors);
        Assert.StartsWith("第 8 行：", error);
        Assert.Contains(reason, error);
    }

    [Theory]
    [InlineData("浮点", "", 1d)]
    [InlineData("16位整数", " 0.10 ", 0.1)]
    [InlineData("16位整数", "1E-05", 0.00001)]
    [InlineData("位", "1", 1d)]
    [InlineData("16位整数", "0", null)]
    [InlineData("16位整数", "-0.1", null)]
    [InlineData("16位整数", "0,1", null)]
    [InlineData("16位整数", "十", null)]
    [InlineData("位", "0.1", null)]
    public void Scale_DefaultsToOne_AndMustBePositive(string type, string text, double? expected)
    {
        var result = PointTable.Parse(Plc, [new(3, type == "位" ? "M1" : "D1", "名", type, "只读", "", text)], Areas);
        if (expected is { } scale) Assert.Equal((decimal)scale, Assert.Single(result.Points).Scale);
        else Assert.Contains("倍数", Assert.Single(result.Errors));
    }

    [Theory]
    [InlineData("16位整数", " 0 = 关闭 ；1＝110V\n\n 2=220V; ", "0=关闭;1=110V;2=220V")]
    [InlineData("16位整数", "10=低速;-25=反转;80=高速", "10=低速;-25=反转;80=高速")]
    [InlineData("16位无符号整数", "65535=全开", "65535=全开")]
    [InlineData("位", "1=启动;0=停止", "1=启动;0=停止")]
    [InlineData("浮点", " ; ", "")]
    [InlineData("16位整数", "关闭", null, "格式不对")]
    [InlineData("16位整数", "1=", null, "格式不对")]
    [InlineData("16位整数", "一=110V", null, "格式不对")]
    [InlineData("16位整数", "0=关闭 1=110V", null, "格式不对")]
    [InlineData("16位整数", "1=110V;1=220V", null, "参数 1 重复")]
    [InlineData("16位整数", "1=110V;2=110V", null, "名称“110V”重复")]
    [InlineData("16位整数", "40000=高", null, "-32768 至 32767")]
    [InlineData("16位无符号整数", "-1=反转", null, "0 至 65535")]
    [InlineData("位", "2=启动", null, "0 至 1")]
    [InlineData("浮点", "1=开", null, "暂不支持点表")]
    public void Presets_AcceptAnyValuesAndNames(string type, string text, string? expected, string? reason = null)
    {
        var result = PointTable.Parse(Plc, [new(3, type == "位" ? "M1" : "D1", "名", type, "读写", "", "", text)], Areas);
        if (expected is not null) Assert.Equal(expected, Assert.Single(result.Points).Presets);
        else Assert.Contains(reason!, Assert.Single(result.Errors));
    }

    [Fact]
    public void Switch_RemembersItsStates_WhateverTheNames()
    {
        Assert.Equal("0=OFF;1=ON", Write(("0", ""), ("1", "ON"), PointType.Bit));
        Assert.Equal("5=OFF;-1=ON", Write((" 5 ", null), ("-1", " "), PointType.Int16));
        Assert.Equal("OFF:0=OFF;ON:1=心跳复位", Write(("0", "OFF"), ("1", " 心跳复位 "), PointType.Int16));
        Refuse(("", ""), ("1", ""), PointType.Int16, "OFF 的触发值应为 -32768 至 32767 的整数");
        Refuse(("0", ""), ("2", ""), PointType.Bit, "ON 的触发值应为 0 至 1 的整数");
        Refuse(("0", ""), ("1.5", ""), PointType.UInt16, "ON 的触发值应为 0 至 65535 的整数");
        Refuse(("1", ""), ("01", ""), PointType.Int16, "不能相同");
        Refuse(("0", "停"), ("1", "停"), PointType.Int16, "名称“停”重复");
        Refuse(("0", "a;b"), ("1", ""), PointType.Int16, "OFF 的名称不能包含等号和分号");
        Refuse(("0", "on"), ("1", "运行"), PointType.Int16, "不能对调");

        static string Write((string?, string?) off, (string?, string?) on, PointType type) => PointPresets.FromSwitch(off, on, type);

        static void Refuse((string?, string?) off, (string?, string?) on, PointType type, string reason) =>
            Assert.Contains(reason, Assert.Throws<ArgumentException>(() => PointPresets.FromSwitch(off, on, type)).Message);
    }

    [Theory]
    [InlineData("3=On;7=off", 7, 3, "3=On;7=off")]
    [InlineData("ON:1=运行;OFF:0=停止", 0, 1, "OFF:0=停止;ON:1=运行")]
    [InlineData(" on ： 2 = 运行 \n off:1=停止", 1, 2, "OFF:1=停止;ON:2=运行")]
    [InlineData("OFF:0=OFF;ON:1=ON", 0, 1, "0=OFF;1=ON")]
    [InlineData("0=停止;1=ON", null, null, "0=停止;1=ON")]
    [InlineData("1=运行;0=停止", null, null, "1=运行;0=停止")]
    [InlineData("0=OFF;1=ON;2=AUTO", null, null, "0=OFF;1=ON;2=AUTO")]
    [InlineData("", null, null, "")]
    public void Switch_IsRecognisedByStateOrDefaultNames(string text, int? off, int? on, string written)
    {
        Assert.Null(PointPresets.TryParse(text, PointType.Int16, out var table));
        Assert.Equal((off, on), (table.Switch?.Off.Value, table.Switch?.On.Value));
        Assert.Equal(written, table.Text);
    }

    [Theory]
    [InlineData("OFF:0=停止", "只能有 OFF 和 ON 两项")]
    [InlineData("OFF:0=停止;1=运行", "只能有 OFF 和 ON 两项")]
    [InlineData("OFF:0=停止;OFF:1=运行", "只能有 OFF 和 ON 两项")]
    [InlineData("OFF:0=停止;ON:1=运行;2=检修", "只能有 OFF 和 ON 两项")]
    [InlineData("AUTO:0=停止;ON:1=运行", "格式不对")]
    [InlineData("OFF:0=ON;ON:1=OFF", "不能对调")]
    public void Switch_WithWrongStates_IsRefused(string text, string reason) =>
        Assert.Contains(reason, PointPresets.TryParse(text, PointType.Int16, out _));

    [Fact]
    public void PresetRows_BecomeOneText_AndIncompleteRowsAreNamed()
    {
        Assert.Equal("0=关闭;-3=反转", PointPresets.FromRows([(" 0 ", "关闭 "), (null, " "), ("-3", "反转")]));
        Reject("第 2 行缺少参数名称", ("0", "关闭"), ("1", ""));
        Reject("第 1 行缺少预设参数", ("", "关闭"));
        Reject("第 1 行不能包含等号和分号", ("0", "关=闭"));
        Reject("第 1 行不能包含等号和分号", ("0", "关；闭"));
        Reject("至少填写一行", ("", null));
        Reject("至少填写一行");

        void Reject(string reason, params (string?, string?)[] rows) =>
            Assert.Contains(reason, Assert.Throws<ArgumentException>(() => PointPresets.FromRows(rows)).Message);
    }

    [Fact]
    public void Presets_AndScale_CannotBeCombined()
    {
        PointRow row = new(3, "D1", "名", "16位整数", "读写", "", "0.1", "0=关闭");
        Assert.Contains("不用填倍数", Assert.Single(PointTable.Parse(Plc, [row], Areas).Errors));
        Assert.Equal("", PointTable.ScaleOf(PointTable.ParseOne(Plc, row with { Scale = "1" }, Areas)));
    }

    [Fact]
    public void Scale_InExcelMayBeANumberOrText_AndOldFilesHaveNoColumn()
    {
        Edit(sheet =>
        {
            string[] headers = ["点位", "名称", "数据类型", "倍数", "读写", "说明"];
            for (var i = 0; i < headers.Length; i++) sheet.Cell(1, i + 1).Value = headers[i];
            for (var row = 2; row <= 4; row++)
            {
                sheet.Cell(row, 1).Value = $"D{row}";
                sheet.Cell(row, 2).Value = $"温度{row}";
                sheet.Cell(row, 3).Value = "16位整数";
                sheet.Cell(row, 5).Value = "只读";
            }
            sheet.Cell(2, 4).Value = 0.1;
            sheet.Cell(3, 4).Value = "0.01";
        });
        Assert.Equal([0.1m, 0.01m, 1m], Import().Points.Select(point => point.Scale));

        using (var book = new XLWorkbook(FilePath))
        {
            book.Worksheet(1).Column(4).Delete();
            book.Save();
        }
        Assert.Equal([1m, 1m, 1m], Import().Points.Select(point => point.Scale));
    }

    [Fact]
    public void TablesSavedBeforeScales_StillOpen_AndGainTheColumnWhenSaved()
    {
        var (project, _, first, _) = CreateProject();
        var editor = new TopologyEditor(project);
        editor.ReplacePoints(first.Id, Sample(first.Id));
        editor.Save();
        using (var db = Connect(project))
            db.Execute("ALTER TABLE ConnectionPoints DROP COLUMN Scale; ALTER TABLE ConnectionPoints DROP COLUMN Presets; ALTER TABLE ConnectionPoints DROP COLUMN Step;");

        var old = TopologyProject.Open(project.DatabaseFilePath);
        Assert.All(old.GetPoints(), point => Assert.Equal((1, ""), (point.Scale, point.Presets)));
        editor = new TopologyEditor(old);
        editor.UpdatePoint(old.GetPoints()[0], old.GetPoints()[0] with { Scale = 0.1m });
        editor.UpdatePoint(old.GetPoints()[5], old.GetPoints()[5] with { Presets = "0=停" });
        editor.Save();
        Assert.Equal([(0.1m, ""), (1, ""), (1, ""), (1, ""), (1, ""), (1, "0=停")],
            TopologyProject.Open(project.DatabaseFilePath).GetPoints().Select(point => (point.Scale, point.Presets)));
    }

    [Fact]
    public void EveryConflictingRow_IsReported()
    {
        var result = PointTable.Parse(Plc,
        [
            new(2, "D100", "电压", "浮点", "只读", ""), new(3, "D101", "电流", "16位整数", "只读", ""),
            new(4, "D99", "功率", "32位整数", "只读", ""), new(5, "D100", "温度", "浮点", "只读", ""),
            new(6, "D102", "电压", "16位整数", "只读", ""), new(7, "M100", "启动", "位", "读写", "")
        ], Areas);
        Assert.Collection(result.Errors,
            error => Assert.Contains("D101 与 D100“电压”重叠", error), error => Assert.Contains("D99 与 D100“电压”重叠", error),
            error => Assert.Contains("D100 重复", error), error => Assert.Contains("“电压”已被点位 D100 使用", error));
    }

    [Fact]
    public void Points_AreSavedPerPlc_AndSurviveUnrelatedChanges()
    {
        var (project, bus, first, second) = CreateProject();
        using (var db = Connect(project))
            Assert.Equal(0, db.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master WHERE name='ConnectionPoints'"));

        var editor = new TopologyEditor(project);
        editor.ReplacePoints(first.Id, Sample(first.Id));
        // 不同 PLC 可以使用同一份点表。
        editor.ReplacePoints(second.Id, Sample(second.Id));
        Assert.Empty(project.GetPoints());
        editor.Save();
        PlcPoint[] expected = [.. Sample(first.Id), .. Sample(second.Id)];
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(expected, reopened.GetPoints());

        editor = new TopologyEditor(reopened);
        editor.ReplacePoints(first.Id, Sample(first.Id));
        Assert.False(editor.HasChanges);
        editor.UpdateDevice(first with { Name = "改名" });
        editor.RenameBus(bus.Id, "改名");
        editor.SetChildCount(editor.Root.Id, 1);
        editor.Save();
        reopened.Save(reopened.SnapshotTree());
        reopened.Reload();
        Assert.Equal(expected, reopened.GetPoints());

        editor = new TopologyEditor(reopened);
        editor.DeleteDevice(first.Id);
        editor.Save();
        Assert.Equal(Sample(second.Id), TopologyProject.Open(project.DatabaseFilePath).GetPoints());
        editor = new TopologyEditor(reopened);
        editor.DeleteBus(bus.Id);
        editor.Save();
        Assert.Empty(TopologyProject.Open(project.DatabaseFilePath).GetPoints());
    }

    [Fact]
    public void SinglePoints_AreAddedMovedAndDeleted_WithoutTouchingOthers()
    {
        var (project, _, first, second) = CreateProject();
        var editor = new TopologyEditor(project);
        editor.ReplacePoints(second.Id, Sample(second.Id));
        var table = Sample(first.Id);
        foreach (var point in table) editor.AddPoint(point);
        var inserted = new PlcPoint(first.Id, "D", 300, "新增", PointType.Int16, false, "");
        editor.AddPoint(inserted, before: table[2]);
        // 改编号时可以占用自己原来的位置。
        var moved = table[1] with { Number = 99, Type = PointType.Int32, Name = "移动" };
        editor.UpdatePoint(table[1], moved);
        editor.DeletePoints(first.Id, [table[0], table[4], table[5]]);
        editor.Save();

        PlcPoint[] expected = [moved, inserted, table[2], table[3]];
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(expected, reopened.GetPoints().Where(point => point.DeviceId == first.Id));
        Assert.Equal(Sample(second.Id), reopened.GetPoints().Where(point => point.DeviceId == second.Id));

        editor = new TopologyEditor(reopened);
        editor.UpdatePoint(inserted, inserted);
        editor.DeletePoints(first.Id, []);
        Assert.False(editor.HasChanges);
        Reject("与 D102“累计”重叠", () => editor.UpdatePoint(inserted, inserted with { Number = 101, Type = PointType.Float }));
        Reject("“累计”已被点位 D102 使用", () => editor.AddPoint(inserted with { Number = 400, Name = "累计" }));
        Reject("“累计”已被点位 D102 使用", () => editor.UpdatePoint(moved, moved with { Name = "累计" }));
        Reject("未找到点位", () => editor.UpdatePoint(table[0], table[0] with { Name = "已删除" }));
        Assert.False(editor.HasChanges);
        Assert.Equal(expected, editor.GetPoints(first.Id));

        void Reject(string reason, Action action) => Assert.Contains(reason, Assert.ThrowsAny<Exception>(action).Message);
    }

    [Fact]
    public void NextAddress_SkipsUsedNumbers_AndStopsAtTheEnd()
    {
        var points = Sample(Plc);
        Assert.Equal("D201", Next(points[0]));
        Assert.Equal("D105", Next(points[3]));
        // D100 之后的两个编号都被占用，浮点需要连续两个空位。
        Assert.Equal("D105", Next(points[1]));
        Assert.Equal("M101", Next(null));
        Assert.Equal("D0", PointTable.NextAddress([], null, Areas));
        Assert.Equal("", PointTable.NextAddress([], null, []));
        Assert.Equal("", Next(points[1] with { Number = 7998 }));

        string Next(PlcPoint? after) => PointTable.NextAddress(points, after, Areas);
    }

    [Fact]
    public void AddressBefore_UsesTheGap_OrFallsBackToTheNextFreePoint()
    {
        var points = Sample(Plc);
        Assert.Equal("D199", Before(points[0]));
        // D98 和 D99 都空闲，放得下一个浮点。
        Assert.Equal("D98", Before(points[1]));
        // D102 前面是 D100 的浮点，没有空位。
        Assert.Equal("D105", Before(points[2]));
        Assert.Equal("M99", Before(points[5]));
        PlcPoint first = new(Plc, "D", 0, "起点", PointType.Int16, false, "");
        Assert.Equal("D1", PointTable.AddressBefore([first], first, Areas));

        string Before(PlcPoint point) => PointTable.AddressBefore(points, point, Areas);
    }

    [Fact]
    public void PastedPoints_TakeTheNextFreeNumberAndName_ButKeepTheRest()
    {
        PlcPoint first = new(Plc, "D", 101, "L1测试电源控制", PointType.Int16, true, "说明", 1, "0=OFF;1=ON");
        var table = new List<PlcPoint> { first, first with { Number = 102, Name = "L2测试电源控制" }, first with { Number = 104, Name = "风扇" } };
        // 连续粘贴同一个点位，跳过已占用的编号和名称。
        for (var i = 0; i < 3; i++) table.AddRange(PointCopy.Paste([first], table, Plc, Areas, canWrite: true));
        Assert.Equal([first with { Number = 103, Name = "L3测试电源控制" }, first with { Number = 105, Name = "L4测试电源控制" },
            first with { Number = 106, Name = "L5测试电源控制" }], table[3..]);

        // 32 位数据占两个编号，粘贴后仍不重叠。
        var sample = Sample(Plc);
        var pasted = PointCopy.Paste(sample, sample, Plc, Areas, canWrite: false);
        Assert.Equal(["D201", "D105", "D107", "D109", "D111", "M101"], pasted.Select(point => point.Address));
        Assert.All(pasted, point => Assert.False(point.CanWrite));
        Assert.Empty(PointTable.Parse(Plc, sample.Concat(pasted).Select(PointTable.RowOf), Areas).Errors);

        // 粘贴到另一台 PLC，没有冲突时编号和名称不变。
        var other = Guid.CreateVersion7();
        Assert.Equal([first with { DeviceId = other }], PointCopy.Paste([first], [], other, Areas, canWrite: true));
    }

    [Theory]
    [InlineData("温度设定", "温度设定2")]
    [InlineData("通道09", "通道10")]
    [InlineData("1号柜3路输出", "1号柜4路输出")]
    [InlineData("L1测试220V", "L2测试220V")]
    [InlineData("220V输出1", "220V输出2")]
    [InlineData("老化85℃", "老化85℃2")]
    [InlineData("99999999999999999999", "999999999999999999992")]
    public void PastedName_CountsUp_ButLeavesValuesWithUnits(string name, string expected)
    {
        PlcPoint point = new(Plc, "D", 0, name, PointType.Int16, true, "");
        Assert.Equal(expected, Assert.Single(PointCopy.Paste([point], [point], Plc, Areas, canWrite: true)).Name);
    }

    [Fact]
    public void Paste_IsRejected_WhenNothingFits()
    {
        PlcPoint last = new(Plc, "D", 7999, "末尾", PointType.Int16, true, "");
        Assert.Contains("没有空闲的编号", Assert.Throws<ArgumentException>(() => PointCopy.Paste([last], [last], Plc, Areas, true)).Message);
        Assert.Contains("支持的点位区", Assert.Throws<ArgumentException>(() =>
            PointCopy.Paste([last], [], Plc, [TestDevices.Bits], true)).Message);
    }

    [Fact]
    public void SpacedArea_RefusesOddNumbers_AndFindsOverlapsAndFreeNumbers()
    {
        PointArea[] areas = [TestDevices.Vw];
        var result = PointTable.Parse(Plc,
        [
            new(2, "VW100", "启动", "16位整数", "读写", ""), new(3, "vw102", "流量", "浮点", "只读", ""),
            new(4, "VW106", "温度", "16位整数", "只读", ""), new(5, "VW101", "奇数", "16位整数", "只读", ""),
            new(6, "VW104", "重叠", "16位整数", "只读", ""), new(7, "VW20478", "末尾", "16位整数", "只读", ""),
            new(8, "VW20478", "越界", "浮点", "只读", ""), new(9, "VW20480", "越界2", "16位整数", "只读", "")
        ], areas);
        Assert.Equal(["VW100", "VW102", "VW106", "VW20478"], result.Points.Select(point => point.Address));
        Assert.All(result.Points, point => Assert.Equal(2, point.Step));
        Assert.Collection(result.Errors,
            error => Assert.Contains("VW 的编号应为 2 的倍数", error), error => Assert.Contains("VW104 与 VW102“流量”重叠", error),
            error => Assert.Contains("应为 VW0 至 VW20476", error), error => Assert.Contains("应为 VW0 至 VW20478", error));

        var points = result.Points;
        Assert.Equal("VW108", PointTable.NextAddress(points, points[0], areas));
        Assert.Equal("VW98", PointTable.AddressBefore(points, points[0], areas));
        Assert.Equal(["VW108", "VW110"], PointCopy.Paste([points[0], points[0]], points, Plc, areas, true).Select(point => point.Address));

        // 模板里的示例也要能通过校验。
        PointTableFile.Write(FilePath, [], areas);
        using var book = new XLWorkbook(FilePath);
        book.Worksheet("点表").Delete();
        book.Save();
        var examples = PointTable.Parse(Plc, PointTableFile.Read(FilePath), areas);
        Assert.Empty(examples.Errors);
        Assert.Equal(["VW100", "VW104", "VW108"], examples.Points.Select(point => point.Address));
    }

    [Fact]
    public void Import_PicksTheModelThatHasTheAreas_OnlyWhenTheCurrentOneDoesNot()
    {
        var plc = DeviceDefinition.CreateMany(Guid.CreateVersion7(), TestDevices.Easy302, "PLC", 1, 1)[0];
        var switched = Check(plc, "VW100", "VW102");
        Assert.Equal((TestDevices.Smart, 2), (switched.NewModel, switched.Points.Count));
        Assert.All(switched.Points, point => Assert.Equal(2, point.Step));
        // 换了型号仍有错误时，只报真正的错误。
        var broken = Check(plc, "VW100", "VW100", "VW103");
        Assert.Equal(TestDevices.Smart, broken.NewModel);
        Assert.Collection(broken.Errors, error => Assert.Contains("VW100 重复", error), error => Assert.Contains("2 的倍数", error));

        Assert.Null(Check(plc, "D1", "M2").NewModel);
        Assert.Null(Check(plc with { Model = TestDevices.Smart.Id }, "VW100").NewModel);
        // 没有型号同时支持时，按当前型号报错。
        foreach (var rows in new string[][] { ["X1"], ["D1", "VW2"] })
        {
            var refused = Check(plc, rows);
            Assert.Null(refused.NewModel);
            Assert.Contains("当前型号支持的点位区为 D、M", Assert.Single(refused.Errors));
        }

        // 写错的点位不影响判断型号。
        Assert.Equal(TestDevices.Smart, Check(plc, "VW100", "", "102").NewModel);

        static PointImport Check(DeviceDefinition device, params string[] addresses) => PointImport.Check(device,
            [.. addresses.Select((address, i) => new PointRow(i + 2, address, $"名称{i}", "16位整数", "读写", ""))], TestDevices.Drivers);
    }

    [Fact]
    public void SpacedPoints_KeepTheirSpacing_AndAreCheckedOnOpenWithoutADriver()
    {
        var (project, _, first, _) = CreateProject();
        var editor = new TopologyEditor(project);
        PlcPoint[] points = [new(first.Id, "VW", 100, "流量", PointType.Float, false, "", Step: 2), new(first.Id, "VW", 104, "启动", PointType.Int16, true, "", Step: 2)];
        editor.ReplacePoints(first.Id, points);
        Assert.Throws<InvalidOperationException>(() => editor.UpdatePoint(points[1], points[1] with { Number = 102 }));
        editor.Save();
        Assert.Equal(points, TopologyProject.Open(project.DatabaseFilePath).GetPoints());
        using (var db = Connect(project)) db.Execute("UPDATE ConnectionPoints SET Number=102 WHERE Position=1");
        Assert.False(TopologyProject.TryOpen(project.DatabaseFilePath, out _, out var error));
        Assert.Contains("重叠", error);
    }

    [Fact]
    public void TypedPoint_ReportsEveryMistakeWithoutARowNumber()
    {
        var point = Sample(Plc)[1];
        Assert.Equal(point, PointTable.ParseOne(Plc, PointTable.RowOf(point), Areas));
        Assert.Equal("缺少点位。缺少名称。", Assert.Throws<ArgumentException>(() =>
            PointTable.ParseOne(Plc, new(0, "", " ", "位", "只读", ""), Areas)).Message);
        Assert.Contains("超出范围", Assert.Throws<ArgumentException>(() =>
            PointTable.ParseOne(Plc, new(0, "M8000", "名", "位", "只读", ""), Areas)).Message);
        Assert.Equal([TestDevices.Bits, TestDevices.Words, null, null],
            new[] { " m1", "D", "X1", null }.Select(text => PointTable.AreaOf(text, Areas)));
    }

    [Fact]
    public void RejectedOrStaleTables_ChangeNothing()
    {
        var (project, _, first, second) = CreateProject();
        var stale = new TopologyEditor(TopologyProject.Open(project.DatabaseFilePath));
        var editor = new TopologyEditor(project);
        Assert.Throws<InvalidOperationException>(() => editor.ReplacePoints(first.Id, Sample(second.Id)));
        Assert.False(editor.HasChanges);
        editor.ReplacePoints(first.Id, Sample(first.Id));
        editor.Save();

        stale.ReplacePoints(second.Id, Sample(second.Id));
        Assert.Contains("点位表已发生修改", Assert.Throws<InvalidOperationException>(stale.Save).Message);
        Assert.Equal(Sample(first.Id), TopologyProject.Open(project.DatabaseFilePath).GetPoints());
        // 旧版程序不认识点表，删除模块时会被外键拦下。
        using var db = Connect(project);
        Assert.Throws<SqliteException>(() => db.Execute("DELETE FROM ConnectionDevices"));
    }

    [Theory]
    [InlineData("UPDATE ConnectionPoints SET Type='Double' WHERE Position=0", "数据类型“Double”无法识别")]
    [InlineData("UPDATE ConnectionPoints SET Number=101 WHERE Position=0", "重叠")]
    [InlineData("DELETE FROM ConnectionDevices", "所属的模块不存在")]
    [InlineData("UPDATE ConnectionPoints SET Scale='x' WHERE Position=0", "倍数“x”无法识别")]
    [InlineData("UPDATE ConnectionPoints SET Scale='0' WHERE Position=0", "倍数无效")]
    [InlineData("UPDATE ConnectionPoints SET Presets='5=x' WHERE Position=5", "参数应为 0 至 1")]
    [InlineData("ALTER TABLE ConnectionPoints RENAME COLUMN Note TO Old", "点位表无效")]
    public void DamagedTables_AreRejectedOnOpen(string damage, string reason)
    {
        var (project, _, first, _) = CreateProject();
        var editor = new TopologyEditor(project);
        editor.ReplacePoints(first.Id, Sample(first.Id));
        editor.Save();
        using (var db = Connect(project)) db.Execute("PRAGMA foreign_keys=OFF; " + damage);
        Assert.False(TopologyProject.TryOpen(project.DatabaseFilePath, out _, out var error));
        Assert.Contains(reason, error);
    }

    [Fact]
    public void PointTableFile_Write_OverwritesAtomicallyWithoutLeavingTempFiles()
    {
        var first = Sample(Plc)[..2];
        var second = Sample(Plc)[2..4];
        PointTableFile.Write(FilePath, first, Areas);
        PointTableFile.Write(FilePath, second, Areas);

        Assert.Equal(second.Select(p => p.Address), Import().Points.Select(p => p.Address));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void Parse_InvalidBindingRow_DoesNotCauseFalseDuplicateOnFollowingRow()
    {
        var bad = new PointRow(2, "D100", "温度", "16位整数", "读写", "")
        {
            Owner = new(PointOwnerKind.TemperatureZone, Guid.CreateVersion7()),
            Role = PointRole.TemperatureActual
        };
        var good = new PointRow(3, "D100", "电流", "16位整数", "只读", "");

        var result = PointTable.Parse(Plc, [bad, good], Areas);
        var error = Assert.Single(result.Errors);
        Assert.Contains("实际温度须为只读", error);
        Assert.DoesNotContain("重复", error);
        var valid = Assert.Single(result.Points);
        Assert.Equal(("D100", "电流"), (valid.Address, valid.Name));
    }

    [Fact]
    public void PointReading_Plan_WithStaleStepOneOnSpacedArea_ComputesCountFromAreaStep()
    {
        var stalePoint = new PlcPoint(Plc, "VW", 100, "温度", PointType.Int16, false, "", Step: 1);
        var block = Assert.Single(PointReading.Plan([stalePoint], [TestDevices.Vw], 125));
        Assert.Equal((100, 1), (block.Start, block.Count));
    }

    private static PlcPoint[] Sample(Guid device) =>
    [
        new(device, "D", 200, "计数", PointType.Int16, false, ""), new(device, "D", 100, "电压", PointType.Float, false, "单位 V", 0.001m),
        new(device, "D", 102, "累计", PointType.Int32, true, "=1+1"), new(device, "D", 104, "状态字", PointType.UInt16, false, "多行\n说明", 12.5m),
        new(device, "D", 110, "输入电压", PointType.Int16, true, "", 1, "-1=故障;0=关闭;80=220V"),
        new(device, "M", 100, "启动", PointType.Bit, true, "1 为启动", 1, "1=启动")
    ];

    private PointTableResult Import() => PointTable.Parse(Plc, PointTableFile.Read(FilePath), Areas);

    private void Edit(Action<IXLWorksheet> edit)
    {
        using var book = new XLWorkbook();
        edit(book.AddWorksheet("Sheet1"));
        book.SaveAs(FilePath, new SaveOptions { EvaluateFormulasBeforeSaving = true });
    }

    private (TopologyProject Project, BusDefinition Bus, DeviceDefinition First, DeviceDefinition Second) CreateProject()
    {
        var project = TopologyProject.Create(_directory, "点位");
        var editor = new TopologyEditor(project);
        var bus = editor.CreateBus("485", new SerialEndpoint("COM3"));
        var devices = editor.CreateDevices(bus.Id, TestDevices.Easy302, "PLC", count: 2);
        editor.Save();
        return (project, bus, devices[0], devices[1]);
    }

    private static SqliteConnection Connect(TopologyProject project)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = project.DatabaseFilePath, Pooling = false, ForeignKeys = true }.ConnectionString);
        connection.Open();
        return connection;
    }
}
