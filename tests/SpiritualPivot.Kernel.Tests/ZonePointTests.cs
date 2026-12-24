using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>点位绑定到温区，绑定随点位走。</summary>
public sealed class ZonePointTests : IDisposable
{
    private const NodeGroupKind Zone = NodeGroupKind.TemperatureZone;
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "SpiritualPivot.ZonePointTests", Guid.NewGuid().ToString("N"));
    private readonly TopologyProject _project;
    private readonly DeviceDefinition _plc;

    public ZonePointTests()
    {
        _project = TopologyProject.Create(_tempRoot, "温区点位");
        var editor = new TopologyEditor(_project);
        var bus = editor.CreateBus("485", new TcpClientEndpoint("127.0.0.1", 502));
        _plc = editor.CreateDevices(bus.Id, TestDevices.Easy302, "PLC", 7)[0];
        editor.ReplacePoints(_plc.Id, [Point(100, "设定温度"), Point(101, "实际温度"), Point(102, "风机")]);
        editor.CreateGroup(Zone);
        editor.CreateGroup(Zone);
        editor.Save();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public void Binding_SavesAndReopens_AndSurvivesOtherWrites()
    {
        var editor = new TopologyEditor(_project);
        var zones = editor.GetGroups(Zone);
        Bind(editor, 100, zones[0].Id);
        Bind(editor, 101, zones[1].Id);
        Assert.True(editor.HasChanges);
        editor.Save();
        Assert.Equal([zones[0].Id, zones[1].Id, null], Zones(Reopen()));

        // 节点表和温区表重写时，绑定不能丢。
        _project.Save(_project.SnapshotTree());
        var next = new TopologyEditor(_project);
        next.RenameGroup(Zone, zones[0].Id, "高温区");
        next.Save();
        Assert.Equal([zones[0].Id, zones[1].Id, null], Zones(Reopen()));
    }

    [Fact]
    public void Point_BelongsToOneZone_AndCanMoveOrRelease()
    {
        var editor = new TopologyEditor(_project);
        var zones = editor.GetGroups(Zone);
        Bind(editor, 100, zones[0].Id);
        Bind(editor, 100, zones[1].Id);
        Assert.Equal([zones[1].Id, null, null], Zones(editor));
        Bind(editor, 100, null);
        Assert.Equal([null, null, null], Zones(editor));
        Assert.Throws<KeyNotFoundException>(() => Bind(editor, 100, Guid.CreateVersion7()));
    }

    [Fact]
    public void DeletingZone_KeepsPointsUnbound_AndDeletingPointsKeepsZone()
    {
        var editor = new TopologyEditor(_project);
        var zones = editor.GetGroups(Zone);
        Bind(editor, 100, zones[0].Id);
        Bind(editor, 101, zones[1].Id);
        editor.Save();

        var next = new TopologyEditor(_project);
        next.DeleteGroup(Zone, zones[0].Id);
        next.DeletePoints(_plc.Id, [Find(next, 101)]);
        next.Save();
        Assert.Equal([null, null], Zones(Reopen()));
        Assert.Equal(zones[1].Id, Assert.Single(Reopen().GetTemperatureZones()).Id);
    }

    [Fact]
    public void Import_KeepsZoneOfSameAddress_AndPasteDoesNotCopyIt()
    {
        var zone = Guid.CreateVersion7();
        PlcPoint[] current = [Point(100, "设定温度") with { ZoneId = zone }, Point(101, "实际温度") with { ZoneId = zone }];
        var next = PointFunctions.KeepZones([Point(100, "新名称"), Point(200, "新点位")], current);
        Assert.Equal([zone, null], next.Select(point => point.ZoneId));
        Assert.Equal(1, PointFunctions.CountLost(next, current));
        Assert.Null(PointCopy.Paste([current[0]], current, _plc.Id, [TestDevices.Words], canWrite: true).Single().ZoneId);
    }

    [Fact]
    public void OldPointTable_WithoutZoneColumn_OpensUnbound_AndSaveAddsIt()
    {
        Execute("ALTER TABLE ConnectionPoints RENAME TO Old;" +
            "CREATE TABLE ConnectionPoints AS SELECT DeviceId, Area, Number, Name, Position, Type, CanWrite, Note, Scale, Presets, Step, Function FROM Old;" +
            "DROP TABLE Old; DROP TABLE TemperatureZoneMembers; DROP TABLE TemperatureZones;");
        var old = Reopen();
        Assert.Equal([null, null, null], Zones(old));

        var editor = new TopologyEditor(old);
        var zone = editor.CreateGroup(Zone);
        Bind(editor, 101, zone.Id);
        editor.Save();
        Assert.Equal([null, zone.Id, null], Zones(Reopen()));
    }

    [Fact]
    public void Database_RejectsPointOfMissingZone()
    {
        Assert.Throws<SqliteException>(() => Execute($"UPDATE ConnectionPoints SET ZoneId = '{Guid.CreateVersion7():D}';"));
        Execute($"PRAGMA foreign_keys = OFF; UPDATE ConnectionPoints SET ZoneId = '{Guid.CreateVersion7():D}';");
        Assert.False(TopologyProject.TryOpen(_project.DatabaseFilePath, out _, out var error));
        Assert.Contains("温区不存在", error);
    }

    private PlcPoint Point(int number, string name) => new(_plc?.Id ?? Guid.Empty, "D", number, name, PointType.Int16, true, "", 0.1m);
    private PlcPoint Find(TopologyEditor editor, int number) => editor.GetPoints(_plc.Id).Single(point => point.Number == number);
    private void Bind(TopologyEditor editor, int number, Guid? zoneId) => editor.SetPointZone(Find(editor, number), zoneId);
    private Guid?[] Zones(TopologyEditor editor) => [.. editor.GetPoints(_plc.Id).Select(point => point.ZoneId)];
    private static Guid?[] Zones(TopologyProject project) => [.. project.GetPoints().Select(point => point.ZoneId)];
    private TopologyProject Reopen() => TopologyProject.Open(_project.DatabaseFilePath);

    private void Execute(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_project.DatabaseFilePath};Pooling=False;Foreign Keys=True");
        connection.Open();
        connection.Execute(sql);
    }
}
