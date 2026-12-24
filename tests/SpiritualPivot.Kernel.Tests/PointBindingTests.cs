using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class PointBindingTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Bindings.").FullName;
    private readonly TopologyProject _project;
    private readonly Guid _bus, _plc, _node, _other;
    private readonly PlcPoint _voltage, _output, _heat, _status, _total;

    public PointBindingTests()
    {
        _project = TopologyProject.Create(_directory, "绑定");
        var editor = new TopologyEditor(_project);
        editor.SetChildCount(editor.Root.Id, 2);
        (_node, _other) = (editor.GetChildren(editor.Root.Id)[0].Id, editor.GetChildren(editor.Root.Id)[1].Id);
        _bus = editor.CreateBus("485", new SerialEndpoint("COM3")).Id;
        _plc = editor.CreateDevices(_bus, TestDevices.Easy302, "PLC")[0].Id;
        _voltage = new(_plc, "D", 100, "电压选择", PointType.Int16, true, "", 1, "0=关闭;1=110V;2=220V");
        _output = new(_plc, "M", 20, "输出", PointType.Bit, true, "");
        _heat = new(_plc, "D", 101, "温度设定", PointType.Int16, true, "", 0.1m);
        _status = new(_plc, "D", 102, "状态", PointType.Int16, false, "");
        _total = new(_plc, "D", 104, "累计", PointType.Int32, true, "");
        editor.ReplacePoints(_plc, [_voltage, _output, _heat, _status, _total]);
        editor.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Bindings_KeepOrder_AndSurviveUnrelatedChanges()
    {
        var editor = new TopologyEditor(_project);
        var first = editor.AddBinding(_node, null, _output, "ON", "OFF");
        var second = editor.AddBinding(_node, first.ChannelId, _voltage, " 220V ", "关闭");
        var third = editor.AddBinding(_node, first.ChannelId, _heat, "30.04", null);
        // 没有通道时自动新建，其余绑到同一通道。
        Assert.Equal(first.ChannelId, Assert.Single(editor.GetChannels(_node)).Id);
        Assert.Equal(("220V", "关闭"), (second.OnStart, second.OnStop));
        Assert.Equal(300, PointControl.FromText(_heat, third.OnStart).Value);

        editor.MoveBinding(second, up: true);
        editor.MoveBinding(second, up: true);
        editor.MoveBinding(third, up: false);
        Assert.Empty(_project.GetBindings());
        editor.Save();
        PointBinding[] expected = [second, first, third];
        var reopened = TopologyProject.Open(_project.DatabaseFilePath);
        Assert.Equal(expected, reopened.GetBindings());

        editor = new TopologyEditor(reopened);
        editor.RenameChannel(_node, first.ChannelId, "改名");
        editor.SetChildCount(editor.Root.Id, 3);
        editor.UpdateDevice(editor.GetDevices()[0] with { Name = "改名" });
        editor.Save();
        reopened.Save(reopened.SnapshotTree());
        reopened.RenameNode(_node, "改名");
        reopened.Reload();
        Assert.Equal(expected, reopened.GetBindings());
    }

    [Fact]
    public void OnePoint_BelongsToOneChannel()
    {
        var editor = new TopologyEditor(_project);
        var owner = editor.AddBinding(_node, null, _output, "ON", "OFF");
        Assert.True(editor.IsBound(_output));
        Assert.Contains("已绑定到“", Assert.Throws<InvalidOperationException>(() =>
            editor.AddBinding(_other, null, _output, "ON", "OFF")).Message);
        Assert.Empty(editor.GetChannels(_other));

        var other = editor.AddBinding(_other, null, _voltage, "110V", "关闭");
        Assert.Throws<InvalidOperationException>(() => editor.UpdateBinding(other, other.ChannelId, _output, "ON", ""));
        var moved = editor.UpdateBinding(other, other.ChannelId, _heat, "", "0");
        Assert.False(editor.IsBound(_voltage));
        Assert.Equal([moved], editor.GetBindings(other.ChannelId));
        Assert.Equal([owner], editor.GetBindings(owner.ChannelId));
        editor.DeleteBinding(owner);
        Assert.False(editor.IsBound(_output));
    }

    [Fact]
    public void NodeBindings_CrossChannels_AndMoveWithinTheNode()
    {
        var editor = new TopologyEditor(_project);
        var (left, right) = (editor.CreateChannel(_node).Id, editor.CreateChannel(_node).Id);
        var first = editor.AddBinding(_node, left, _output, "ON", "OFF");
        var foreign = editor.AddBinding(_other, null, _heat, "30", "");
        var second = editor.AddBinding(_node, right, _voltage, "220V", "关闭");
        Assert.Equal([first, second], editor.GetNodeBindings(_node));

        // 跳过其他节点的绑定，只和同一节点的相邻项交换。
        editor.MoveBinding(second, up: true);
        Assert.Equal([second, first], editor.GetNodeBindings(_node));
        editor.MoveBinding(foreign, up: true);
        Assert.Equal([foreign], editor.GetNodeBindings(_other));
        Assert.Equal([second, first], editor.GetNodeBindings(_node));

        var moved = editor.UpdateBinding(second, left, _voltage, "110V", "关闭");
        Assert.Equal([moved, first], editor.GetBindings(left));
        Assert.Empty(editor.GetBindings(right));
        editor.Save();
        Assert.Equal([moved, first], new TopologyEditor(_project).GetNodeBindings(_node));
    }

    [Fact]
    public void InvalidContent_IsRejected_AndLeavesNoChannel()
    {
        var editor = new TopologyEditor(_project);
        Reject("开始时写的“380V”不对，应为 关闭、110V、220V", _voltage, "380V", "关闭");
        Reject("停止时写的“1”不对，应为 ON、OFF", _output, "ON", "1");
        Reject("应为 -3276.8 至 3276.7 的数字", _heat, "4000", "");
        Reject("至少要填一项", _output, " ", null);
        Reject("不能下发", _status, "1", "0");
        Reject("不能下发", _total, "1", "0");
        Assert.Throws<KeyNotFoundException>(() => editor.AddBinding(_node, null, _output with { Number = 99 }, "ON", "OFF"));
        Assert.Empty(editor.GetChannels(_node));
        Assert.False(editor.HasChanges);

        void Reject(string reason, PlcPoint point, string? start, string? stop) =>
            Assert.Contains(reason, Assert.Throws<ArgumentException>(() => editor.AddBinding(_node, null, point, start, stop)).Message);
    }

    [Fact]
    public void EditingPoints_MovesBinding_OrIsRejected()
    {
        var editor = new TopologyEditor(_project);
        var channel = editor.AddBinding(_node, null, _voltage, "220V", "关闭").ChannelId;
        var moved = _voltage with { Number = 200, Name = "改名", Presets = "0=关闭;5=220V" };
        editor.UpdatePoint(_voltage, moved);
        Assert.Equal((200, "220V"), (editor.GetBindings(channel)[0].Number, editor.GetBindings(channel)[0].OnStart));
        // 绑定的是名称，PLC 中的参数改了也跟着变。
        Assert.Equal(5, PointControl.FromText(moved, editor.GetBindings(channel)[0].OnStart).Value);

        Reject(moved with { Presets = "0=关闭;5=380V" });
        Reject(moved with { CanWrite = false });
        Assert.Equal(moved, editor.GetPoints(_plc)[0]);
        // 编号冲突时点位和绑定都不变。
        Assert.Throws<InvalidOperationException>(() => editor.UpdatePoint(moved, moved with { Number = _heat.Number }));
        Assert.Equal(200, editor.GetBindings(channel)[0].Number);
        editor.Save();
        Assert.Equal(200, Assert.Single(TopologyProject.Open(_project.DatabaseFilePath).GetBindings()).Number);

        void Reject(PlcPoint next) => Assert.Contains("请先修改绑定",
            Assert.Throws<InvalidOperationException>(() => editor.UpdatePoint(moved, next)).Message);
    }

    [Fact]
    public void ReplacingOrDeletingPoints_DropsOnlyBrokenBindings()
    {
        var editor = Bound(out var channel);
        PlcPoint[] next = [_voltage with { Presets = "0=关闭" }, _output with { Name = "新名称" }, _status];
        Assert.Equal(2, editor.CountLostBindings(_plc, next));
        Assert.Equal(3, editor.CountLostBindings(_plc, []));
        editor.ReplacePoints(_plc, next);
        Assert.Equal(["M20"], editor.GetBindings(channel).Select(binding => binding.Address));
        editor.DeletePoints(_plc, [next[1]]);
        Assert.Empty(editor.GetBindings(channel));
        editor.Save();
    }

    [Fact]
    public void RemovingChannelNodeOrPlc_DropsBindings()
    {
        Check((editor, channel) => editor.DeleteChannel(_node, channel));
        Check((editor, _) => editor.SetChildCount(editor.Root.Id, 0));
        Check((editor, _) => editor.DeleteDevice(_plc));
        Check((editor, _) => editor.DeleteBus(_bus));

        void Check(Action<TopologyEditor, Guid> remove)
        {
            var editor = Bound(out var channel);
            remove(editor, channel);
            Assert.False(editor.IsBound(_output));
        }
    }

    [Fact]
    public void RemovingNodeDirectly_DropsItsBindingsOnDisk()
    {
        var editor = Bound(out var channel);
        editor.DeleteBinding(editor.GetBindings(channel)[2]);
        var kept = editor.AddBinding(_other, null, _heat, "", "0");
        editor.Save();
        _project.RemoveNode(_node);
        Assert.Equal([kept], TopologyProject.Open(_project.DatabaseFilePath).GetBindings());
    }

    [Fact]
    public void StaleProject_CannotOverwriteBindings()
    {
        var stale = new TopologyEditor(TopologyProject.Open(_project.DatabaseFilePath));
        // 先建好通道，另一份只差绑定。
        Bound(out _).Save();
        stale.AddBinding(_other, null, _output, "ON", "OFF");
        Assert.Throws<InvalidOperationException>(stale.Save);

        var behind = TopologyProject.Open(_project.DatabaseFilePath);
        var editor = new TopologyEditor(_project);
        editor.DeleteBinding(_project.GetBindings()[0]);
        editor.Save();
        Assert.Contains("点位绑定已发生修改",
            Assert.Throws<InvalidOperationException>(() => behind.Save(behind.SnapshotTree())).Message);
        // 旧版程序不认识绑定，删除点位时会被外键拦下。
        using var db = Connect();
        Assert.Throws<SqliteException>(() => db.Execute("DELETE FROM ConnectionPoints"));
    }

    [Theory]
    [InlineData("DELETE FROM ConnectionPoints WHERE Area='M'", "不在点位表中")]
    [InlineData("UPDATE ConnectionPoints SET CanWrite=0 WHERE Area='M'", "不能下发")]
    [InlineData("UPDATE ChannelPoints SET OnStart='x' WHERE Area='M'", "开始时写的“x”不对")]
    [InlineData("DELETE FROM ChannelTwins", "绑定的通道不存在")]
    [InlineData("ALTER TABLE ChannelPoints RENAME COLUMN OnStop TO Old", "点位绑定无效")]
    public void DamagedBindings_AreRejectedOnOpen(string damage, string reason)
    {
        Bound(out _).Save();
        using (var db = Connect()) db.Execute("PRAGMA foreign_keys=OFF; " + damage);
        Assert.False(TopologyProject.TryOpen(_project.DatabaseFilePath, out _, out var error));
        Assert.Contains(reason, error);
    }

    private TopologyEditor Bound(out Guid channel)
    {
        var editor = new TopologyEditor(_project);
        channel = editor.AddBinding(_node, null, _voltage, "220V", "关闭").ChannelId;
        editor.AddBinding(_node, channel, _output, "ON", "OFF");
        editor.AddBinding(_node, channel, _heat, "30", "");
        return editor;
    }

    private SqliteConnection Connect()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = _project.DatabaseFilePath, Pooling = false, ForeignKeys = true }.ConnectionString);
        connection.Open();
        return connection;
    }
}
