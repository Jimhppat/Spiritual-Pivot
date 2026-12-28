using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class BusDeviceTests : IDisposable
{
    private static readonly DeviceModel Easy302 = TestDevices.Easy302;
    private static readonly DeviceModel Exclusive = new("test-exclusive", "独占模块", "PLC", null);
    private readonly string _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Devices.").FullName;
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Batch_TakesConsecutiveStations_AndSurvivesReopenAndUnrelatedSaves()
    {
        var project = TopologyProject.Create(_directory, "模块");
        var editor = new TopologyEditor(project);
        var bus = editor.CreateBus("485", new SerialEndpoint("COM3"));
        var other = editor.CreateBus("网关", new TcpClientEndpoint("127.0.0.1", 502));
        var batch = editor.CreateDevices(bus.Id, Easy302, " 电源 ", station: 9, count: 3);
        var plc = editor.CreateDevices(bus.Id, Easy302, "PLC").Single();
        // 从站号只需在同一条总线上唯一。
        var remote = editor.CreateDevices(other.Id, Easy302, "PLC").Single();
        Assert.Equal([("电源-09", "9"), ("电源-10", "10"), ("电源-11", "11")], batch.Select(device => (device.Name, device.Address)));
        Assert.Equal(("PLC", "1"), (plc.Name, plc.Address));
        Assert.Empty(project.GetDevices());
        editor.Save();

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        DeviceDefinition[] expected = [.. batch, plc, remote];
        Assert.Equal(expected, reopened.GetDevices());
        var change = new TopologyEditor(reopened);
        change.SetChildCount(change.Root.Id, 2);
        change.RenameBus(bus.Id, "改名");
        change.Save();
        reopened.RemoveNode(reopened.GetChildren(reopened.Root.Id)[0].Id);
        reopened.Save(reopened.SnapshotTree());
        reopened.Save(reopened.SnapshotTree(), reopened.GetBarcodeDefaults(), reopened.GetControlGroups(), reopened.GetChannels());
        reopened.Reload();
        Assert.Equal(expected, reopened.GetDevices());
    }

    [Fact]
    public void RejectedDraft_AddsNothing()
    {
        var project = TopologyProject.Create(_directory, "校验");
        var editor = new TopologyEditor(project);
        var bus = editor.CreateBus("485", new SerialEndpoint("COM3"));
        var plc = editor.CreateDevices(bus.Id, Easy302, "PLC", station: 5).Single();
        var last = editor.CreateDevices(bus.Id, Easy302, "末位", station: 247).Single();
        editor.Save();
        editor = new TopologyEditor(project);

        // 一批中只要有一个冲突，整批都不加入。
        Reject("从站号 5 已被模块“PLC”使用。", () => editor.CreateDevices(bus.Id, Easy302, "电源", station: 3, count: 4));
        Reject("该总线已有同名模块“PLC”。", () => editor.CreateDevices(bus.Id, Easy302, " PLC ", station: 6));
        Reject("从站号应为 1 至 247。", () => editor.CreateDevices(bus.Id, Easy302, "电源", station: 0));
        Reject("从站号 240 至 248 超出范围，应为 1 至 247。", () => editor.CreateDevices(bus.Id, Easy302, "电源", station: 240, count: 9));
        Reject("超出范围", () => editor.CreateDevices(bus.Id, Easy302, "电源", station: 2, count: int.MaxValue));
        Reject("数量必须为正整数。", () => editor.CreateDevices(bus.Id, Easy302, "电源", station: 6, count: 0));
        Reject("模块名称不能为空。", () => editor.CreateDevices(bus.Id, Easy302, "  ", station: 6));
        Reject("总线不存在", () => editor.CreateDevices(Guid.CreateVersion7(), Easy302, "电源"));
        Reject("独占总线", () => editor.CreateDevices(bus.Id, Exclusive, "扫码"));
        Reject("从站号 5 已被模块“PLC”使用。", () => editor.UpdateDevice(last with { Address = "5" }));
        Reject("从站号应为正整数。", () => editor.UpdateDevice(last with { Address = "07" }));
        Reject("从站号应为 1 至 247。", () => Easy302.AddressOf(248));
        Reject("该总线已有同名模块“PLC”。", () => editor.UpdateDevice(last with { Name = "PLC" }));
        Assert.False(editor.HasChanges);
        Assert.Equal([plc, last], editor.GetDevices());

        void Reject(string reason, Action action) => Assert.Contains(reason, Assert.ThrowsAny<Exception>(action).Message);
    }

    [Fact]
    public void ModuleWithoutStation_OwnsTheBus_InWhateverOrderItIsAdded()
    {
        var first = new BusDefinition(Guid.CreateVersion7(), "A", new SerialEndpoint("COM1"));
        var second = new BusDefinition(Guid.CreateVersion7(), "B", new SerialEndpoint("COM2"));
        var alone = Assert.Single(DeviceDefinition.CreateMany(first.Id, Exclusive, "独占", station: 1, count: 1));
        var shared = Assert.Single(DeviceDefinition.CreateMany(first.Id, Easy302, "PLC", station: 1, count: 1));
        Assert.Equal("", alone.Address);
        Assert.Contains("只能挂一个", Assert.Throws<ArgumentException>(() => DeviceDefinition.CreateMany(first.Id, Exclusive, "独占", 1, 2)).Message);

        Validate(alone);
        Validate(alone, shared with { BusId = second.Id });
        foreach (var devices in new[] { [alone, shared], [shared, alone], new[] { alone, alone with { Id = Guid.CreateVersion7(), Name = "另一个" } } })
            Assert.Contains("独占总线", Assert.Throws<InvalidOperationException>(() => Validate(devices)).Message);
        Assert.Equal(("", "3"), (Exclusive.AddressOf(3), Easy302.AddressOf(3)));

        void Validate(params DeviceDefinition[] devices) => DeviceDefinition.Validate(devices, [first, second]);
    }

    [Fact]
    public void EditAndDelete_AreSaved_AndDeletingABusTakesOnlyItsOwnModules()
    {
        var project = TopologyProject.Create(_directory, "增删");
        var editor = new TopologyEditor(project);
        var keep = editor.CreateBus("保留", new SerialEndpoint("COM1"));
        var drop = editor.CreateBus("删除", new SerialEndpoint("COM2"));
        var kept = editor.CreateDevices(keep.Id, Easy302, "电源", count: 3);
        editor.CreateDevices(drop.Id, Easy302, "电源", count: 3);
        editor.Save();

        editor = new TopologyEditor(project);
        editor.DeleteBus(drop.Id);
        editor.DeleteDevice(kept[0].Id);
        // 腾出的从站号可以马上使用。
        editor.UpdateDevice(kept[1] with { Name = " 改名 ", Address = "1" });
        editor.UpdateDevice(kept[2]);
        editor.Save();
        Assert.Equal([kept[1] with { Name = "改名", Address = "1" }, kept[2]], TopologyProject.Open(project.DatabaseFilePath).GetDevices());

        editor = new TopologyEditor(project);
        editor.DeleteBus(keep.Id);
        editor.Save();
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Empty(reopened.GetBuses());
        Assert.Empty(reopened.GetDevices());
    }

    [Fact]
    public void FailedOrStaleSave_KeepsCommittedModulesAndDraft()
    {
        var (project, bus, plc) = CreateWithPlc("事务");
        var stale = TopologyProject.Open(project.DatabaseFilePath);
        var editor = new TopologyEditor(project);
        editor.UpdateDevice(plc with { Address = "2" });
        editor.Save();
        var late = new TopologyEditor(stale);
        late.CreateDevices(bus.Id, Easy302, "电源", station: 3);
        Assert.Contains("总线模块已发生修改", Assert.Throws<InvalidOperationException>(late.Save).Message);

        using (var db = Connect(project))
            db.Execute("CREATE TRIGGER RejectDevice BEFORE INSERT ON ConnectionDevices BEGIN SELECT RAISE(ABORT, 'reject'); END;");
        editor = new TopologyEditor(project);
        editor.RenameBus(bus.Id, "草稿");
        editor.UpdateDevice(plc with { Address = "9" });
        Assert.Throws<SqliteException>(editor.Save);
        Assert.True(editor.HasChanges);
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal("485", Assert.Single(reopened.GetBuses()).Name);
        Assert.Equal(plc with { Address = "2" }, Assert.Single(reopened.GetDevices()));
    }

    [Fact]
    public void ProjectsWithoutModules_StayUntouched_AndAnOlderProgramCannotOrphanModules()
    {
        var legacy = TopologyProject.Create(_directory, "旧项目");
        var editor = new TopologyEditor(legacy);
        editor.CreateBus("485", new SerialEndpoint("COM1"));
        editor.Save();
        using (var db = Connect(legacy))
            Assert.Equal(0, db.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master WHERE name='ConnectionDevices'"));
        Assert.Empty(TopologyProject.Open(legacy.DatabaseFilePath).GetDevices());

        var (project, _, plc) = CreateWithPlc("新项目");
        using (var db = Connect(project))
        {
            // 旧版程序保存总线时清空再插入，不认识模块。
            Rewrite(db, keep: true);
            Assert.Throws<SqliteException>(() => Rewrite(db, keep: false));
        }
        Assert.Equal(plc, Assert.Single(TopologyProject.Open(project.DatabaseFilePath).GetDevices()));

        static void Rewrite(SqliteConnection db, bool keep)
        {
            using var transaction = db.BeginTransaction();
            db.Execute("CREATE TEMP TABLE Saved AS SELECT * FROM ConnectionBuses; DELETE FROM ConnectionBuses;", transaction: transaction);
            if (keep) db.Execute("INSERT INTO ConnectionBuses SELECT * FROM Saved;", transaction: transaction);
            db.Execute("DROP TABLE Saved;", transaction: transaction);
            transaction.Commit();
        }
    }

    [Theory]
    [InlineData("UPDATE ConnectionDevices SET Model=' '", "没有型号")]
    [InlineData("UPDATE ConnectionDevices SET Address='0'", "从站号应为")]
    [InlineData("UPDATE ConnectionDevices SET Id='x'", "模块")]
    [InlineData("DELETE FROM ConnectionBuses", "总线不存在")]
    [InlineData("ALTER TABLE ConnectionDevices RENAME COLUMN Address TO Old", "模块")]
    public void DamagedModules_AreRejectedOnOpen(string damage, string reason)
    {
        var (project, _, _) = CreateWithPlc("损坏");
        using (var db = Connect(project)) db.Execute("PRAGMA foreign_keys=OFF; " + damage);
        Assert.False(TopologyProject.TryOpen(project.DatabaseFilePath, out _, out var error));
        Assert.Contains(reason, error);
    }

    [Fact]
    public void UnknownModel_StillOpens_AndSurvivesOtherEdits()
    {
        var (project, bus, plc) = CreateWithPlc("缺少驱动");
        using (var db = Connect(project)) db.Execute("UPDATE ConnectionDevices SET Model='future-model'");

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        var expected = plc with { Model = "future-model" };
        Assert.Equal(expected, Assert.Single(reopened.GetDevices()));
        var editor = new TopologyEditor(reopened);
        editor.RenameBus(bus.Id, "改名");
        editor.Save();
        Assert.Equal(expected, Assert.Single(TopologyProject.Open(project.DatabaseFilePath).GetDevices()));
    }

    private (TopologyProject Project, BusDefinition Bus, DeviceDefinition Plc) CreateWithPlc(string name)
    {
        var project = TopologyProject.Create(_directory, name);
        var editor = new TopologyEditor(project);
        var bus = editor.CreateBus("485", new SerialEndpoint("COM3"));
        var plc = editor.CreateDevices(bus.Id, Easy302, "PLC").Single();
        editor.Save();
        return (project, bus, plc);
    }

    private static SqliteConnection Connect(TopologyProject project)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = project.DatabaseFilePath, Pooling = false, ForeignKeys = true }.ConnectionString);
        connection.Open();
        return connection;
    }
}
