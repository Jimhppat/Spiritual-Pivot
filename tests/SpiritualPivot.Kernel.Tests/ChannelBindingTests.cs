using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class ChannelBindingTests : IDisposable
{
    private static readonly DeviceModel Source = new("source", "源载", "双向源载", 127, LineCount: 4);
    private readonly string _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Bindings.").FullName;
    private readonly TopologyProject _project;
    private readonly BusDefinition _bus;
    private readonly DeviceDefinition[] _devices;
    private readonly ChannelTwin[] _channels;

    /// <summary>一个柜体，六个产品位各一个通道，两个四路模块。</summary>
    public ChannelBindingTests()
    {
        _project = TopologyProject.Create(_directory, "映射", new RegularTopologyPlan(new TopologyProfile(false, false, false), [1, 6]));
        var editor = new TopologyEditor(_project);
        var positions = editor.EnumerateNodes(editor.Root.Id).Where(node => node.Type == NodeType.ProductPosition).ToArray();
        _channels = [.. positions.Select(node => editor.CreateChannel(node.Id))];
        _bus = editor.CreateBus("总线", new SerialEndpoint("COM3"));
        _devices = [.. editor.CreateDevices(_bus.Id, Source, "源载", station: 1, count: 2)];
        editor.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Mapping_IsSavedWithTheProject_AndKeptByUnrelatedSaves()
    {
        var editor = new TopologyEditor(_project);
        editor.SetChannelBindings([Bind(0, 1, 2)]);
        editor.SetChannelBindings([Bind(1, 0, 4)]);
        Assert.Empty(_project.GetChannelBindings());
        // 没有保存就放弃，不影响项目。
        Assert.Empty(new TopologyEditor(_project).GetChannelBindings());
        editor.Save();

        var expected = ChannelBinding.Sort([Bind(0, 1, 2), Bind(1, 0, 4)]);
        _project.Save(_project.SnapshotTree());
        _project.Save(_project.SnapshotTree(), _project.GetBarcodeDefaults(), _project.GetControlGroups(), _project.GetChannels());
        _project.RenameNode(_channels[0].NodeId, "改名");
        Assert.Equal(expected, Reopen().GetChannelBindings());

        var next = new TopologyEditor(Reopen());
        next.SetChannelBindings([Bind(0, 1, 2)]);
        next.ClearChannelBinding(_channels[5].Id);
        Assert.False(next.HasChanges);
        next.ClearChannelBinding(_channels[0].Id);
        next.Save();
        Assert.Equal([Bind(1, 0, 4)], Reopen().GetChannelBindings());
    }

    [Fact]
    public void OneLine_BelongsToOneChannel_AndRejectedBatchChangesNothing()
    {
        var editor = new TopologyEditor(_project);
        editor.SetChannelBindings([Bind(0, 0, 1), Bind(1, 0, 2)]);
        var before = editor.GetChannelBindings();
        Reject("第 1 路已被通道", Bind(2, 1, 1), Bind(3, 0, 1));
        Reject("路号应为正整数", Bind(2, 1, 0));
        Reject("重复映射", Bind(2, 1, 1), Bind(2, 1, 2));
        Reject("不存在的通道", new ChannelBinding(Guid.CreateVersion7(), _devices[0].Id, 3));
        Reject("映射的模块不存在", new ChannelBinding(_channels[2].Id, Guid.CreateVersion7(), 3));
        Assert.Equal(before, editor.GetChannelBindings());

        // 同一批里可以互换。
        editor.SetChannelBindings([Bind(0, 0, 2), Bind(1, 0, 1)]);
        Assert.Equal([Bind(1, 0, 1), Bind(0, 0, 2)], editor.GetChannelBindings());

        void Reject(string reason, params ChannelBinding[] bindings) =>
            Assert.Contains(reason, Assert.Throws<InvalidOperationException>(() => editor.SetChannelBindings(bindings)).Message);
    }

    [Fact]
    public void Deleting_ChannelsModulesOrNodes_ReleasesOnlyTheirMappings()
    {
        SaveMappings();
        var editor = new TopologyEditor(_project);
        editor.DeleteChannel(_channels[0].NodeId, _channels[0].Id);
        Assert.Equal(5, editor.GetChannelBindings().Count);
        editor.DeleteDevice(_devices[1].Id);
        Assert.Equal([Bind(1, 0, 2), Bind(2, 0, 3), Bind(3, 0, 4)], editor.GetChannelBindings());
        Assert.Equal(1, editor.GetChannelCount(_channels[5].NodeId));
        editor.SetChildCount(editor.GetNode(_channels[0].NodeId).ParentId!.Value, 3);
        Assert.Equal([Bind(1, 0, 2), Bind(2, 0, 3)], editor.GetChannelBindings());
        editor.Save();
        Assert.Equal([Bind(1, 0, 2), Bind(2, 0, 3)], Reopen().GetChannelBindings());

        // 不经过编辑会话直接删除节点，映射也要清理。
        _project.RemoveNode(_channels[1].NodeId);
        Assert.Equal([Bind(2, 0, 3)], Reopen().GetChannelBindings());

        editor = new TopologyEditor(_project);
        editor.DeleteBus(_bus.Id);
        editor.Save();
        Assert.Empty(Reopen().GetChannelBindings());
        Assert.Single(Reopen().GetChannels());
    }

    [Fact]
    public void ModelWithFewerLines_IsRefused_WhileTheyAreMapped()
    {
        SaveMappings();
        var editor = new TopologyEditor(_project);
        var smaller = _devices[0] with { Model = "small" };
        Assert.Contains("新型号没有第 4 路", Assert.Throws<InvalidOperationException>(() => editor.UpdateDevice(smaller, lineCount: 2)).Message);
        Assert.False(editor.HasChanges);
        editor.UpdateDevice(_devices[1] with { Model = "small" }, lineCount: 2);
        // 改名和缺少驱动时不检查路数。
        editor.UpdateDevice(_devices[0] with { Name = "改名" });
        Assert.Equal(6, editor.GetChannelBindings().Count);
    }

    [Fact]
    public void OldProject_OpensUnmapped_AndUnknownLineCountStillOpens()
    {
        using (var db = Connect()) Assert.Equal(0, TableCount(db));
        Assert.Empty(Reopen().GetChannelBindings());
        var editor = new TopologyEditor(_project);
        editor.RenameBus(_bus.Id, "改名");
        editor.Save();
        using (var db = Connect()) Assert.Equal(0, TableCount(db));

        editor = new TopologyEditor(_project);
        editor.SetChannelBindings([Bind(0, 0, 99)]);
        editor.Save();
        Assert.Equal([Bind(0, 0, 99)], Reopen().GetChannelBindings());

        static int TableCount(SqliteConnection db) => db.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master WHERE name='ChannelBindings'");
    }

    [Fact]
    public void ChangedOrDamagedFile_IsRefused()
    {
        SaveMappings();
        var stale = new TopologyEditor(Reopen());
        var editor = new TopologyEditor(_project);
        editor.ClearChannelBinding(_channels[0].Id);
        editor.Save();
        stale.SetChannelBindings([Bind(0, 1, 4)]);
        Assert.Contains("通道映射已发生修改", Assert.Throws<InvalidOperationException>(stale.Save).Message);

        // 旧程序不认识映射，直接删模块会被外键挡住。
        using (var db = Connect())
            Assert.Throws<SqliteException>(() => db.Execute("DELETE FROM ConnectionDevices;"));
        using (var db = Connect())
            db.Execute("PRAGMA foreign_keys = OFF; UPDATE ChannelBindings SET DeviceId = @id WHERE Line = 4;", new { id = Guid.CreateVersion7() });
        Assert.Contains("映射的模块不存在", Assert.Throws<InvalidDataException>(() => Reopen()).Message);
    }

    [Fact]
    public void Plan_FillsLinesInOrder_AndReportsConflictsAndShortage()
    {
        LineModule[] modules = [new(_devices[0], 4), new(_devices[1], 4)];
        Guid[] ids = [.. _channels.Select(channel => channel.Id)];
        var plan = ChannelBindingPlan.Create(ids, modules, _devices[0].Id, 3, []);
        Assert.True(plan.CanApply);
        Assert.Equal([Bind(0, 0, 3), Bind(1, 0, 4), Bind(2, 1, 1), Bind(3, 1, 2), Bind(4, 1, 3), Bind(5, 1, 4)], plan.Bindings);

        // 范围内的通道会重新排，只有范围外的才算冲突。
        plan = ChannelBindingPlan.Create(ids[..2], modules, _devices[0].Id, 1, [Bind(0, 0, 2), Bind(5, 0, 1), Bind(4, 1, 1)]);
        Assert.False(plan.CanApply);
        Assert.Equal([Bind(5, 0, 1)], plan.Conflicts);
        Assert.True(ChannelBindingPlan.Create(ids[..2], modules, _devices[0].Id, 1, [Bind(0, 0, 2), Bind(1, 0, 1)]).CanApply);

        plan = ChannelBindingPlan.Create(ids, modules, _devices[1].Id, 2, []);
        Assert.Equal((false, 3, 3), (plan.CanApply, plan.Bindings.Count, plan.Unplaced));
        Assert.False(ChannelBindingPlan.Create([], modules, _devices[0].Id, 1, []).CanApply);
    }

    private ChannelBinding Bind(int channel, int device, int line) => new(_channels[channel].Id, _devices[device].Id, line);

    private void SaveMappings()
    {
        var editor = new TopologyEditor(_project);
        editor.SetChannelBindings([Bind(0, 0, 1), Bind(1, 0, 2), Bind(2, 0, 3), Bind(3, 0, 4), Bind(4, 1, 1), Bind(5, 1, 2)]);
        editor.Save();
    }

    private TopologyProject Reopen() => TopologyProject.Open(_project.DatabaseFilePath);

    private SqliteConnection Connect()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = _project.DatabaseFilePath, ForeignKeys = true, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
}
