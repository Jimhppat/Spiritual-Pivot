using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class BusProjectTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Buses.").FullName;
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void EmptyAndLegacyProjects_PreserveBusesThroughTopologyChangesAndOldSaveOverloads()
    {
        var project = TopologyProject.Create(_directory, "总线");
        using (var db = Connect(project))
            Assert.Equal(0, db.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master WHERE name='ConnectionBuses'"));
        var editor = new TopologyEditor(project);
        var serial = editor.CreateBus(" 串口一 ", new SerialEndpoint("com03", 115200, 7, SerialParity.Even, 2,
            SerialFlowControl.Hardware), new BusTimeouts(1000, 900, 800));
        var tcp = editor.CreateBus("TCP", new TcpClientEndpoint("::1", 65535));
        Assert.Empty(project.GetBuses());
        editor.Save();
        Assert.Equal("COM3", ((SerialEndpoint)serial.Endpoint).PortName);
        Assert.Equal("串口一", serial.Name);
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal([serial, tcp], reopened.GetBuses());
        var change = new TopologyEditor(reopened);
        change.SetChildCount(change.Root.Id, 1);
        change.RenameBus(serial.Id, "改名");
        change.Save();
        reopened.RemoveNode(reopened.GetChildren(reopened.Root.Id).Single().Id);
        reopened.Save(reopened.SnapshotTree());
        reopened.Save(reopened.SnapshotTree(), reopened.GetBarcodeDefaults(), reopened.GetControlGroups(), reopened.GetChannels());
        reopened.Reload();
        Assert.Equal(serial.Id, reopened.GetBuses()[0].Id);
        Assert.Equal("改名", reopened.GetBuses()[0].Name);
        Assert.Equal(tcp, reopened.GetBuses()[1]);
        var remove = new TopologyEditor(reopened);
        remove.DeleteBus(serial.Id);
        remove.DeleteBus(tcp.Id);
        remove.Save();
        Assert.Empty(TopologyProject.Open(project.DatabaseFilePath).GetBuses());
    }

    [Fact]
    public void InvalidDraft_DoesNotChangeSavedOrEditableDefinitions()
    {
        var project = TopologyProject.Create(_directory, "校验");
        var editor = new TopologyEditor(project);
        var first = editor.CreateBus("A", new SerialEndpoint("COM1"));
        var next = editor.CreateBus("B", new TcpClientEndpoint("127.0.0.1", 1));
        editor.Save();
        editor = new TopologyEditor(project);
        Assert.Throws<InvalidOperationException>(() => editor.RenameBus(next.Id, " A "));
        Assert.Throws<InvalidOperationException>(() => editor.CreateBus("C", new SerialEndpoint(@"\\.\com01", 38400)));
        Assert.Throws<InvalidOperationException>(() => editor.CreateBus("D", new TcpClientEndpoint("::ffff:127.0.0.1", 1)));
        Assert.Throws<InvalidOperationException>(() => editor.UpdateBus(new BusDefinition(next.Id, "B", first.Endpoint)));
        Assert.Throws<ArgumentException>(() => new TcpClientEndpoint("localhost", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TcpClientEndpoint("::1", 65536));
        Assert.Throws<ArgumentException>(() => new BusTimeouts(readMs: 0));
        Assert.Throws<ArgumentException>(() => new SerialEndpoint("COM1", dataBits: 5, stopBits: 2));
        Assert.Throws<ArgumentException>(() => new BusDefinition(Guid.NewGuid(), "错误", first.Endpoint));
        Assert.False(editor.HasChanges);
        Assert.Equal([first, next], editor.GetBuses());
    }

    [Fact]
    public void StaleWriteAndFailedSave_PreserveCommittedDataAndDraft()
    {
        var project = TopologyProject.Create(_directory, "事务");
        var stale = TopologyProject.Open(project.DatabaseFilePath);
        var editor = new TopologyEditor(project);
        var bus = editor.CreateBus("原始", new SerialEndpoint("COM4"));
        editor.Save();
        Assert.Throws<InvalidOperationException>(() => stale.Save(stale.SnapshotTree()));
        stale.Reload();
        Assert.Equal(bus, Assert.Single(stale.GetBuses()));
        using (var db = Connect(project))
            db.Execute("CREATE TRIGGER RejectBus BEFORE INSERT ON ConnectionBuses BEGIN SELECT RAISE(ABORT, 'reject'); END;");
        editor = new TopologyEditor(project);
        editor.RenameBus(bus.Id, "草稿");
        editor.SetChildCount(editor.Root.Id, 1);
        Assert.Throws<SqliteException>(() => editor.Save());
        Assert.True(editor.HasChanges);
        Assert.Equal(bus, Assert.Single(project.GetBuses()));
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(1, reopened.NodeCount);
        Assert.Equal(bus, Assert.Single(reopened.GetBuses()));
    }

    [Fact]
    public void InvalidPersistedEndpoint_IsRejectedOnOpen()
    {
        var project = TopologyProject.Create(_directory, "损坏");
        var editor = new TopologyEditor(project);
        editor.CreateBus("网关", new TcpClientEndpoint("::1", 123));
        editor.Save();
        using (var db = Connect(project)) db.Execute("UPDATE ConnectionBuses SET Port=0");
        Assert.False(TopologyProject.TryOpen(project.DatabaseFilePath, out _, out var error));
        Assert.Contains("总线", error);
    }

    private static SqliteConnection Connect(TopologyProject project)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = project.DatabaseFilePath, Pooling = false }.ConnectionString);
        connection.Open();
        return connection;
    }
}
