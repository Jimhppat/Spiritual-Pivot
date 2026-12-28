using Dapper;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class PointBindingTests
{
    [Fact]
    public void ChangingAddressAndOwner_PreservesIdentity_DeletingOwnerOnlyReleasesBinding()
    {
        using var spec = new OfflineControlProject();
        var editor = new TopologyEditor(spec.Project);
        var first = editor.GetPoints(spec.Plc)[0];
        var row = PointTable.RowOf(first) with { Address = "VW200", Name = "新名称" };
        var moved = PointTable.ParseOne(spec.Plc, row, [TestDevices.Vw]);
        Assert.Equal(first with { Number = 200, Name = "新名称" }, moved);
        editor.UpdatePoint(first, moved);
        Assert.Throws<InvalidOperationException>(() => editor.UpdatePoint(moved, moved with { PointId = Guid.CreateVersion7() }));
        var command = editor.SetPointOwner(moved, new(PointOwnerKind.Control, spec.Group), PointRole.GroupRun);
        Assert.Null(command.NodeId);
        Assert.Equal(first.PointId, command.PointId);
        editor.Save();
        var project = spec.Reopen();
        Assert.Equal(command, project.GetPoints()[0]);
        editor = new TopologyEditor(project);
        editor.DeleteGroup(NodeGroupKind.Control, spec.Group);
        editor.PreviewReduction(spec.Cabinet, 5, out var channels, out var released);
        Assert.Equal((1, 1), (channels, released));
        editor.SetChildCount(spec.Cabinet, 5);
        editor.Save();
        var points = spec.Reopen().GetPoints();
        Assert.Equal(6, points.Count);
        Assert.Equal(command.Bind(null), points[0]);
        Assert.Null(points[5].Owner);
        Assert.Equal(PointRole.None, points[5].Role);
        Assert.Equal(spec.Layers[4], points[4].NodeId);
    }

    [Fact]
    public void DirectTopologySave_ReleasesMissingPhysicalOwner()
    {
        using var spec = new OfflineControlProject();
        var tree = spec.Project.SnapshotTree();
        tree.RemoveNode(spec.Layers[0]);
        spec.Project.Save(tree);
        Assert.Null(spec.Reopen().GetPoints()[0].Owner);
    }

    [Fact]
    public void MultipleOwners_WrongSignal_MissingObject_AndDuplicateSignalAreRejected()
    {
        using var spec = new OfflineControlProject();
        var editor = new TopologyEditor(spec.Project);
        var point = editor.GetPoints(spec.Plc)[0];
        var zone = editor.CreateGroup(NodeGroupKind.TemperatureZone);
        Assert.Throws<InvalidOperationException>(() => editor.SetPointZone(point, zone.Id));
        Assert.Throws<InvalidOperationException>(() => editor.UpdatePoint(point, point with { ZoneId = zone.Id }));
        Assert.Throws<InvalidOperationException>(() => editor.UpdatePoint(point, point with { Role = PointRole.GroupRun }));
        Assert.Throws<InvalidOperationException>(() => editor.UpdatePoint(point, point with { Role = PointRole.RunFeedback }));
        Assert.Throws<InvalidOperationException>(() => editor.UpdatePoint(point, point with { NodeId = editor.Root.Id }));
        Assert.Throws<InvalidOperationException>(() => editor.UpdatePoint(point, point with { NodeId = Guid.CreateVersion7() }));
        Assert.Throws<InvalidOperationException>(() => editor.SetPointOwner(point, new(PointOwnerKind.Control, zone.Id)));
        Assert.Throws<InvalidOperationException>(() => editor.SetPointOwner(point, new(PointOwnerKind.Physical, spec.Layers[1]), PointRole.TestPower));
        Assert.Equal(point, editor.GetPoints(spec.Plc)[0]);

        var bus = editor.GetBuses().Single();
        var other = editor.CreateDevices(bus.Id, TestDevices.Smart, "PLC2", 2)[0];
        Assert.Throws<InvalidOperationException>(() => editor.AddPoint(point with { DeviceId = other.Id, PointId = Guid.CreateVersion7() }));
        Assert.Throws<InvalidOperationException>(() => editor.AddPoint(point.Bind(null) with { DeviceId = other.Id }));
        Assert.Empty(editor.GetPoints(other.Id));
    }

    [Fact]
    public void TemperatureSignals_KeepTheirOwnPermissionAndDirection()
    {
        using var spec = new OfflineControlProject(false);
        var editor = new TopologyEditor(spec.Project);
        var zone = editor.CreateGroup(NodeGroupKind.TemperatureZone);
        var owner = new PointOwner(PointOwnerKind.TemperatureZone, zone.Id);
        var target = new PlcPoint(spec.Plc, "VW", 300, "设定", PointType.Int16, true, "", 0.1m,
            Step: 2, Function: PointFunction.TemperatureParameter).Bind(owner, PointRole.TemperatureTarget);
        editor.AddPoint(target);
        Assert.False(PointFunctions.Allows(target, null));
        Assert.Throws<InvalidOperationException>(() => editor.UpdatePoint(target, target with { Role = PointRole.TemperatureActual }));
        editor.AddPoint(new PlcPoint(spec.Plc, "VW", 302, "实测", PointType.Int16, false, "", 0.1m, Step: 2)
            .Bind(owner, PointRole.TemperatureActual));
        editor.Save();
        Assert.Equal([PointRole.TemperatureTarget, PointRole.TemperatureActual], spec.Reopen().GetPoints().Select(p => p.Role));
    }

    [Fact]
    public void LegacySheetCannotTransferBindingsByAddress_AndForeignCopiesGetFreshIds()
    {
        using var spec = new OfflineControlProject();
        var current = spec.Project.GetPoints();
        var first = current[0];
        var second = current[1];
        var legacy = new[] { spec.Switch(first.Number) with { Name = second.Name },
            spec.Switch(second.Number) with { Name = first.Name } };
        var swapped = PointFunctions.RestoreBindings(legacy, current, keepFunctions: true);
        Assert.All(swapped, point => Assert.Null(point.Owner));
        Assert.Equal(6, PointFunctions.CountLost(swapped, current));
        var restored = PointFunctions.RestoreBindings([spec.Switch(102) with { Function = PointFunction.None }], current, true);
        Assert.Equal(first, Assert.Single(restored));
        var copied = Assert.Single(PointCopy.Paste([first], current, spec.Plc, [TestDevices.Vw], true));
        var foreign = Assert.Single(PointFunctions.RestoreBindings([first with { DeviceId = Guid.CreateVersion7() }], current, false));
        foreach (var copy in new[] { copied, foreign })
        {
            Assert.NotNull(copy.PointId);
            Assert.NotEqual(first.PointId, copy.PointId);
            Assert.Null(copy.Owner);
            Assert.Equal(PointRole.None, copy.Role);
        }
    }

    [Fact]
    public void DuplicateAndMalformedSheetIds_AreReportedWithRowNumbers()
    {
        using var spec = new OfflineControlProject();
        var row = PointTable.RowOf(spec.Project.GetPoints()[0]);
        var parsed = PointTable.Parse(spec.Plc,
            [row, row with { Number = 3, Address = "VW150", Name = "新" }, row with { Number = 4, Identity = "abc" }], [TestDevices.Vw]);
        Assert.Collection(parsed.Errors, error => Assert.Contains("第 3 行：点位标识重复", error),
            error => Assert.Contains("第 4 行：点位标识应为 UUID v7", error));
    }

    [Fact]
    public void OldPointColumns_AreReadWithoutMigration_ThenSavedAndGuarded()
    {
        using var spec = new OfflineControlProject();
        using var db = spec.Connect();
        db.Execute("""
            DROP INDEX IX_ConnectionPoints_PointId;
            ALTER TABLE ConnectionPoints DROP COLUMN PointId;
            ALTER TABLE ConnectionPoints DROP COLUMN NodeId;
            ALTER TABLE ConnectionPoints DROP COLUMN ControlGroupId;
            ALTER TABLE ConnectionPoints DROP COLUMN Role;
            """);
        var old = spec.Reopen();
        Assert.All(old.GetPoints(), point => Assert.Null(point.PointId));
        const string count = "SELECT count(*) FROM pragma_table_info('ConnectionPoints') WHERE name = 'PointId';";
        Assert.Equal(0, db.ExecuteScalar<int>(count));
        var editor = new TopologyEditor(old);
        var bound = editor.SetPointOwner(old.GetPoints()[0], new(PointOwnerKind.Physical, spec.Cabinet), PointRole.TestPower);
        editor.Save();
        Assert.Equal(1, db.ExecuteScalar<int>(count));
        Assert.Equal(bound, spec.Reopen().GetPoints()[0]);
        Assert.All(spec.Reopen().GetPoints(), point => Assert.NotNull(point.PointId));
        editor = new TopologyEditor(old);
        editor.DeleteGroup(NodeGroupKind.Control, spec.Group);
        db.Execute("UPDATE ConnectionPoints SET Role = 'None' WHERE Number = 102;");
        Assert.Throws<InvalidOperationException>(editor.Save);
        db.Execute("UPDATE ConnectionPoints SET Role = 'Unknown' WHERE Number = 102;");
        Assert.False(TopologyProject.TryOpen(old.DatabaseFilePath, out _, out var error));
        Assert.Contains("信号", error);
    }

    [Fact]
    public void TypedContactorRoles_RequireStartStop_AllowPhysicalAndControl_AndRoundTripInSqlite()
    {
        using var spec = new OfflineControlProject(power: false);
        var editor = new TopologyEditor(spec.Project);
        var groupOwner = new PointOwner(PointOwnerKind.Control, spec.Group);
        var zone = editor.CreateGroup(NodeGroupKind.TemperatureZone);
        var zoneOwner = new PointOwner(PointOwnerKind.TemperatureZone, zone.Id);

        var main = spec.Switch(200).Bind(groupOwner, PointRole.GroupRun);
        var loadOut = spec.Switch(202).Bind(groupOwner, PointRole.LoadOutputContactor);
        var inputSw = spec.Switch(204).Bind(new(PointOwnerKind.Physical, spec.Layers[0]), PointRole.InputSwitchContactor);
        var aux = spec.Switch(206).Bind(groupOwner, PointRole.AuxiliaryContactor);
        editor.AddPoint(main);
        editor.AddPoint(loadOut);
        editor.AddPoint(inputSw);
        editor.AddPoint(aux);

        // 非启停功能、绑到温区、同控制组同接触器类型重复绑定均拒绝。
        var nonStartStop = new PlcPoint(spec.Plc, "VW", 210, "普通", PointType.Int16, true, "", Step: 2)
            .Bind(groupOwner, PointRole.LoadOutputContactor);
        Assert.Throws<InvalidOperationException>(() => editor.AddPoint(nonStartStop));
        Assert.Throws<InvalidOperationException>(() => editor.AddPoint(spec.Switch(212).Bind(zoneOwner, PointRole.LoadOutputContactor)));
        Assert.Throws<InvalidOperationException>(() => editor.AddPoint(spec.Switch(214).Bind(groupOwner, PointRole.LoadOutputContactor)));

        editor.Save();
        var reopened = spec.Reopen().GetPoints();
        Assert.Equal(
            [PointRole.GroupRun, PointRole.LoadOutputContactor, PointRole.InputSwitchContactor, PointRole.AuxiliaryContactor],
            reopened.Select(p => p.Role));
        Assert.Equal(PointRole.LoadOutputContactor, PointBindings.RoleForContactor(PointOwnerKind.Control, "load_output"));
        Assert.Equal("load_output", PointBindings.ContactorCodeOf(PointRole.LoadOutputContactor));
    }
}
