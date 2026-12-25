using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Auth;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>点位的功能：校验、保存、表格和旧项目转换。</summary>
public sealed class PointFunctionTests : IDisposable
{
    private static readonly PointArea[] Areas = [TestDevices.Words, TestDevices.Bits];
    private readonly string _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Functions.").FullName;
    private readonly TopologyProject _project;
    private readonly Guid _plc;
    private readonly PlcPoint _power, _output, _voltage;

    public PointFunctionTests()
    {
        _project = TopologyProject.Create(_directory, "功能");
        var editor = new TopologyEditor(_project);
        editor.SetChildCount(editor.Root.Id, 1);
        _plc = editor.CreateDevices(editor.CreateBus("485", new SerialEndpoint("COM3")).Id, TestDevices.Easy302, "PLC")[0].Id;
        _power = new(_plc, "D", 100, "设备启动", PointType.Int16, true, "", 1, "0=OFF;1=ON");
        _output = new(_plc, "M", 20, "输出", PointType.Bit, true, "");
        _voltage = new(_plc, "D", 101, "电压选择", PointType.Int16, true, "", 1, "0=关闭;1=110V;2=220V");
        editor.ReplacePoints(_plc, [_power, _output, _voltage]);
        editor.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("D1", "16位整数", "读写", "0=OFF;1=ON", "启停", null)]
    [InlineData("M1", "位", "读写", "", "启停", null)]
    [InlineData("M1", "位", "读写", "", " 无 ", null)]
    [InlineData("D1", "16位整数", "只读", "0=OFF;1=ON", "启停", "只能用于读写")]
    [InlineData("D1", "浮点", "读写", "", "启停", "只能用于读写")]
    [InlineData("D1", "16位整数", "读写", "", "启停", "参数 1（开始）和 0（停止）")]
    [InlineData("D1", "16位整数", "读写", "1=复位", "启停", "参数 1（开始）和 0（停止）")]
    [InlineData("D1", "16位整数", "读写", "", "加热", "功能“加热”不对，应为 无、启停、功能设定、温度参数、温度补偿、复位信号")]
    [InlineData("D1", "16位整数", "读写", "1=模式一;2=模式二", "功能设定", null)]
    [InlineData("M1", "位", "读写", "", "功能设定", null)]
    [InlineData("D1", "16位整数", "读写", "", "温度参数", null)]
    [InlineData("D1", "16位整数", "读写", "", "温度补偿", null)]
    [InlineData("D1", "16位整数", "只读", "", "功能设定", "功能“功能设定”只能用于读写")]
    [InlineData("D1", "16位整数", "只读", "", "温度参数", "功能“温度参数”只能用于读写")]
    [InlineData("D1", "浮点", "读写", "", "温度补偿", "功能“温度补偿”只能用于读写")]
    [InlineData("D1", "16位整数", "读写", "1=心跳复位", "复位信号", null)]
    [InlineData("D1", "16位整数", "读写", "0=OFF;1=ON", "复位信号", null)]
    [InlineData("M1", "位", "读写", "", "复位信号", null)]
    [InlineData("D1", "16位整数", "读写", "1=OFF;2=ON", "复位信号", null)]
    [InlineData("D1", "16位整数", "读写", "1=OFF;2=ON", "启停", null)]
    [InlineData("D1", "16位整数", "读写", "OFF:1=停止;ON:2=运行", "启停", null)]
    [InlineData("D1", "16位整数", "读写", "OFF:0=OFF;ON:2=心跳复位", "复位信号", null)]
    [InlineData("D1", "16位整数", "读写", "1=OFF;2=ON;3=AUTO", "启停", "需要开关量")]
    [InlineData("D1", "16位整数", "只读", "1=复位", "复位信号", "功能“复位信号”只能用于读写")]
    [InlineData("D1", "16位整数", "读写", "", "复位信号", "参数 1（复位）")]
    [InlineData("D1", "16位整数", "读写", "0=OFF;2=复位", "复位信号", "参数 1（复位）")]
    public void Function_IsCheckedAgainstThePoint(string address, string type, string access, string presets, string function, string? reason)
    {
        PointRow row = new(1, address, "名", type, access, "", "", presets, function);
        if (reason is null) Assert.Equal(function.Trim(), PointFunctions.TextOf(PointTable.ParseOne(_plc, row, Areas).Function));
        else Assert.Contains(reason, Assert.Throws<ArgumentException>(() => PointTable.ParseOne(_plc, row, Areas)).Message);
    }

    [Theory]
    [InlineData(PointFunction.None, false, PointFunction.None, null)]
    [InlineData(PointFunction.StartStop, false, PointFunction.None, null)]
    [InlineData(PointFunction.Reset, false, PointFunction.None, null)]
    [InlineData(PointFunction.None, true, PointFunction.TemperatureParameter, UserRole.Technician)]
    [InlineData(PointFunction.TemperatureParameter, false, PointFunction.TemperatureParameter, UserRole.Technician)]
    [InlineData(PointFunction.FunctionSetting, true, PointFunction.FunctionSetting, UserRole.Engineer)]
    [InlineData(PointFunction.TemperatureCompensation, true, PointFunction.TemperatureCompensation, UserRole.Engineer)]
    public void Parameter_BelongsToOneKind_WhichDecidesTheRole(PointFunction function, bool hasZone, PointFunction kind, UserRole? needed)
    {
        var point = _power with { Function = function, ZoneId = hasZone ? Guid.CreateVersion7() : null };
        Assert.Equal(kind, PointFunctions.ParameterOf(point));
        Assert.Equal(needed is null, PointFunctions.Allows(point, null));
        foreach (var role in UserRoleInfo.All) Assert.Equal(needed is null || role >= needed, PointFunctions.Allows(point, role));
    }

    [Fact]
    public void Function_IsSavedWithThePoint_AndCannotBecomeInvalid()
    {
        var editor = new TopologyEditor(_project);
        var started = _power with { Function = PointFunction.StartStop };
        editor.UpdatePoint(_power, started);
        Assert.Throws<InvalidOperationException>(() => editor.UpdatePoint(started, started with { CanWrite = false }));
        Assert.Throws<InvalidOperationException>(() => editor.UpdatePoint(started, started with { Presets = "0=OFF" }));
        // 改编号和名称时功能跟着走。
        var moved = started with { Number = 200, Name = "整机启动" };
        var heat = _voltage with { Presets = "", Scale = 0.1m, Function = PointFunction.TemperatureParameter };
        editor.UpdatePoint(_voltage, heat);
        editor.UpdatePoint(started, moved);
        var parameter = _output with { Function = PointFunction.FunctionSetting };
        editor.UpdatePoint(_output, parameter);
        var reset = new PlcPoint(_plc, "D", 336, "故障复位", PointType.Int16, true, "", 1, "OFF:0=OFF;ON:1=故障复位", Function: PointFunction.Reset);
        editor.AddPoint(reset);
        editor.Save();
        Assert.Equal([moved, parameter, heat, reset], TopologyProject.Open(_project.DatabaseFilePath).GetPoints());

        // 早期的“温区设定”并入温度参数。
        Damage("UPDATE ConnectionPoints SET Function='ZoneTemperature' WHERE Number=101");
        Assert.Equal([moved, parameter, heat, reset], TopologyProject.Open(_project.DatabaseFilePath).GetPoints());

        Damage("UPDATE ConnectionPoints SET Function='x' WHERE Number=200");
        Assert.False(TopologyProject.TryOpen(_project.DatabaseFilePath, out _, out var error));
        Assert.Contains("功能“x”无法识别", error);
    }

    [Fact]
    public void Paste_CopiesTheFunction_ExceptIntoTheReadOnlyTable()
    {
        PlcPoint[] table = [_power with { Function = PointFunction.StartStop }];
        Assert.Equal(PointFunction.StartStop, Assert.Single(PointCopy.Paste(table, table, _plc, Areas, canWrite: true)).Function);
        Assert.Equal(PointFunction.None, Assert.Single(PointCopy.Paste(table, table, _plc, Areas, canWrite: false)).Function);
    }

    [Fact]
    public void Excel_CarriesTheFunction_AndTablesWithoutTheColumnKeepIt()
    {
        var path = Path.Combine(_directory, "点表.xlsx");
        PlcPoint[] current = [_power with { Function = PointFunction.StartStop }, _output with { Function = PointFunction.TemperatureCompensation }, _voltage];
        PointTableFile.Write(path, current, Areas);
        Assert.Equal(current, PointTable.Parse(_plc, PointTableFile.Read(path), Areas).Points);

        using (var book = new ClosedXML.Excel.XLWorkbook(path))
        {
            book.Worksheet("点表").Column(8).Delete();
            book.Save();
        }
        var rows = PointTableFile.Read(path);
        Assert.All(rows, row => Assert.Null(row.Function));
        var next = PointTable.Parse(_plc, rows, Areas).Points;
        Assert.Equal(2, PointFunctions.CountLost(next, current));
        Assert.Equal(current, PointFunctions.Keep(next, current));

        // 换了点表后不再适合的，功能去掉。
        next = [next[0] with { Presets = "1=复位" }, next[2]];
        var kept = PointFunctions.Keep(next, current);
        Assert.Equal(next, kept);
        Assert.Equal(2, PointFunctions.CountLost(kept, current));
    }

    /// <summary>旧项目的绑定挂在通道上，开始写 1、停止写 0 的转成启停。</summary>
    [Fact]
    public void LegacyBindings_BecomeFunctions_AndTheOldTableGoes()
    {
        var editor = new TopologyEditor(_project);
        var node = editor.GetChildren(editor.Root.Id)[0].Id;
        var channel = editor.CreateChannel(node).Id;
        editor.Save();
        Damage($"""
            ALTER TABLE ConnectionPoints DROP COLUMN Function;
            CREATE TABLE ChannelPoints (
                DeviceId TEXT NOT NULL, Area TEXT NOT NULL, Number INTEGER NOT NULL, ChannelId TEXT NOT NULL,
                Position INTEGER NOT NULL UNIQUE CHECK(Position >= 0), OnStart TEXT NOT NULL, OnStop TEXT NOT NULL,
                PRIMARY KEY(DeviceId, Area, Number),
                CHECK(length(OnStart) + length(OnStop) > 0),
                FOREIGN KEY(DeviceId, Area, Number) REFERENCES ConnectionPoints(DeviceId, Area, Number) DEFERRABLE INITIALLY DEFERRED,
                FOREIGN KEY(ChannelId) REFERENCES ChannelTwins(Id) DEFERRABLE INITIALLY DEFERRED
            ) STRICT;
            INSERT INTO ChannelPoints SELECT DeviceId, Area, Number, '{channel}', 0, 'ON', 'OFF' FROM ConnectionPoints WHERE Number IN (100);
            INSERT INTO ChannelPoints SELECT DeviceId, Area, Number, '{channel}', 1, 'ON', 'OFF' FROM ConnectionPoints WHERE Number IN (20);
            INSERT INTO ChannelPoints SELECT DeviceId, Area, Number, '{channel}', 2, '220V', '关闭' FROM ConnectionPoints WHERE Number IN (101);
            """);
        PlcPoint[] expected = [_power with { Function = PointFunction.StartStop }, _output with { Function = PointFunction.StartStop }, _voltage];
        var project = TopologyProject.Open(_project.DatabaseFilePath);
        Assert.Equal(expected, project.GetPoints());

        // 只删通道，不改点位；旧表的外键不能拦下保存。
        editor = new TopologyEditor(project);
        editor.DeleteChannel(node, channel);
        editor.Save();
        using var db = Connect();
        Assert.Equal(0, db.ExecuteScalar<int>("SELECT COUNT(*) FROM sqlite_master WHERE name='ChannelPoints'"));
        project = TopologyProject.Open(_project.DatabaseFilePath);
        Assert.Equal(expected, project.GetPoints());
        Assert.Empty(project.GetChannels());
    }

    private void Damage(string sql)
    {
        using var db = Connect();
        db.Execute(sql);
    }

    private SqliteConnection Connect()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = _project.DatabaseFilePath, Pooling = false, ForeignKeys = true }.ConnectionString);
        connection.Open();
        return connection;
    }
}
