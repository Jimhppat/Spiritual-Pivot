using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class ControlPlanTests
{
    private const NodeGroupKind Control = NodeGroupKind.Control;

    [Fact]
    public void RepartitionAndExchangeAddresses_OnlyChangeTheSavedPlan()
    {
        using var spec = new OfflineControlProject();
        var editor = new TopologyEditor(spec.Project);
        var zone = editor.CreateGroup(NodeGroupKind.TemperatureZone);
        editor.AddPoint(spec.Switch(100));
        editor.AddPoint(new PlcPoint(spec.Plc, "VW", 300, "目标", PointType.Int16, true, "", Step: 2,
            Function: PointFunction.TemperatureParameter).Bind(new(PointOwnerKind.TemperatureZone, zone.Id), PointRole.TemperatureTarget));
        editor.AddPoint(new PlcPoint(spec.Plc, "VW", 400, "仿真反馈", PointType.Int16, false, "",
            Presets: "OFF:0=关;ON:1=开", Step: 2).Bind(new(PointOwnerKind.Physical, spec.Layers[0]), PointRole.RunFeedback));
        editor.Save();
        var planner = new ControlPlanner(spec.Project);
        var first = planner.Resolve(spec.Group);
        Assert.Equal(["VW102", "VW104", "VW106"], Addresses(first));
        Assert.Equal((7, 2), (first.Commands[0].Start.Value, first.Commands[0].Stop.Value));
        Assert.Equal("VW400", first.Commands[0].Feedback?.Address);
        Assert.Null(first.Commands[1].Feedback);
        Assert.Equal(spec.Channels[..3], first.Channels);

        editor = new TopologyEditor(spec.Project);
        editor.RemoveFromGroup(Control, [spec.Layers[1]]);
        editor.AddToGroup(Control, spec.Group, [spec.Layers[4]]);
        Assert.True(first.SameTargets(new ControlPlanner(spec.Project).Resolve(spec.Group)));
        editor.Save();
        var regrouped = new ControlPlanner(spec.Project).Resolve(spec.Group);
        Assert.Equal(["VW102", "VW106", "VW110"], Addresses(regrouped));
        Assert.False(first.SameTargets(regrouped));
        Assert.True(first.SameTargets(planner.Resolve(spec.Group)));

        var current = spec.Project.GetPoints();
        PointTableFile.Write(spec.Workbook, current, [TestDevices.Vw]);
        var rows = PointTableFile.Read(spec.Workbook).Select(row => row with
            { Address = row.Address switch { "VW102" => "VW104", "VW104" => "VW102", _ => row.Address } });
        var parsed = PointTable.Parse(spec.Plc, rows, [TestDevices.Vw]);
        Assert.Empty(parsed.Errors);
        var next = PointFunctions.RestoreBindings(parsed.Points, current, keepFunctions: false);
        Assert.Equal(0, PointFunctions.CountLost(next, current));
        editor = new TopologyEditor(spec.Project);
        editor.ReplacePoints(spec.Plc, next);
        editor.Save();
        var exchanged = new ControlPlanner(spec.Reopen()).Resolve(spec.Group);
        Assert.False(regrouped.SameTargets(exchanged));
        Assert.Equal(["VW104", "VW106", "VW110"], Addresses(exchanged));
        Assert.Equal(first.Commands[0].Point.PointId, exchanged.Commands[0].Point.PointId);
        Assert.Equal(first.Commands[0].Feedback, exchanged.Commands[0].Feedback);
    }

    [Fact]
    public async Task SharedPower_BlocksPartialScopeBeforeAnyTarget_AndFullScopeUsesItOnce()
    {
        using var spec = new OfflineControlProject(false);
        var editor = new TopologyEditor(spec.Project);
        editor.AddPoint(spec.Switch(100).Bind(new(PointOwnerKind.Physical, spec.Cabinet), PointRole.TestPower));
        var parent = editor.CreateGroup(Control);
        editor.MoveGroup(Control, spec.Group, parent.Id);
        var other = editor.CreateChildGroup(Control, parent.Id);
        editor.AddToGroup(Control, other.Id, spec.Layers[3..]);
        editor.Save();
        var planner = new ControlPlanner(spec.Reopen());
        var partial = planner.Resolve(spec.Group);
        Assert.Contains("共用电源", partial.Conflict);
        Assert.Empty(partial.Commands);
        await using var runtime = Simulation.Start(spec.Channels);
        Assert.Throws<InvalidOperationException>(() => Simulation.Request(runtime, partial, true));
        Assert.All(spec.Channels, id => Assert.Null(runtime[id].Target));
        var full = planner.Resolve(parent.Id);
        Assert.Null(full.Conflict);
        Assert.Equal("VW100", Assert.Single(full.Commands).Point.Address);
        Assert.Equal(spec.Channels, full.Channels);
        Simulation.Request(runtime, full, true);
        await Until(() => spec.Channels.All(id => runtime.GetPhase(id) == ChannelPhase.Running));
        Simulation.Request(runtime, full, false);
        await Until(() => spec.Channels.All(id => runtime.GetPhase(id) == ChannelPhase.Idle));
    }

    [Fact]
    public void CabinetIds_FollowMembersInPhysicalOrder_AndEmptyGroupHasNone()
    {
        using var spec = new OfflineControlProject(false);
        var editor = new TopologyEditor(spec.Project);
        editor.SetChildCount(editor.Root.Id, 2);
        var second = editor.GetChildren(editor.Root.Id).Single(cabinet => cabinet.Id != spec.Cabinet).Id;
        editor.SetChildCount(second, 1);
        var parent = editor.CreateGroup(Control);
        editor.MoveGroup(Control, spec.Group, parent.Id);
        var other = editor.CreateChildGroup(Control, parent.Id);
        editor.AddToGroup(Control, other.Id, [editor.GetChildren(second).Single().Id]);
        var whole = editor.CreateGroup(Control);
        editor.AddToGroup(Control, whole.Id, spec.Layers[3..]);
        var empty = editor.CreateGroup(Control);
        editor.Save();

        var planner = new ControlPlanner(spec.Reopen());
        Assert.Equal([spec.Cabinet], planner.Resolve(spec.Group).CabinetIds);
        Assert.Equal([second], planner.Resolve(other.Id).CabinetIds);
        Assert.Equal([spec.Cabinet, second], planner.Resolve(parent.Id).CabinetIds);
        Assert.Equal([spec.Cabinet], planner.Resolve(whole.Id).CabinetIds);
        Assert.Empty(planner.Resolve(empty.Id).CabinetIds);
    }

    [Fact]
    public void DirectGroupCommand_OverridesMemberAndDescendantCommands()
    {
        using var spec = new OfflineControlProject();
        var editor = new TopologyEditor(spec.Project);
        var parent = editor.CreateGroup(Control);
        editor.MoveGroup(Control, spec.Group, parent.Id);
        editor.AddPoint(spec.Switch(150).Bind(new(PointOwnerKind.Control, spec.Group), PointRole.GroupRun));
        editor.Save();
        var inherited = new ControlPlanner(spec.Project).Resolve(parent.Id);
        Assert.Equal(["VW150"], Addresses(inherited));
        editor = new TopologyEditor(spec.Project);
        editor.AddPoint(spec.Switch(160).Bind(new(PointOwnerKind.Control, parent.Id), PointRole.GroupRun));
        editor.Save();
        var planner = new ControlPlanner(spec.Reopen());
        Assert.Equal(["VW160"], Addresses(planner.Resolve(parent.Id)));
        Assert.Equal(["VW150"], Addresses(planner.Resolve(spec.Group)));
    }

    [Fact]
    public void MissingOrOverlappingSupply_NeverReturnsAPartialPlan()
    {
        using var spec = new OfflineControlProject();
        var editor = new TopologyEditor(spec.Project);
        editor.DeletePoints(spec.Plc, [editor.GetPoints(spec.Plc)[2]]);
        editor.Save();
        var plan = new ControlPlanner(spec.Project).Resolve(spec.Group);
        Assert.Contains("未绑定", plan.Conflict);
        Assert.Empty(plan.Commands);
        editor = new TopologyEditor(spec.Project);
        editor.AddPoint(spec.Switch(100).Bind(new(PointOwnerKind.Physical, spec.Cabinet), PointRole.TestPower));
        editor.Save();
        plan = new ControlPlanner(spec.Project).Resolve(spec.Group);
        Assert.Contains("重叠", plan.Conflict);
        Assert.Empty(plan.Commands);
    }

    [Fact]
    public async Task LegacyStartStop_DoesNotJoinPlan_AndOnlySelectedChannelsAreSimulated()
    {
        using var spec = new OfflineControlProject(false);
        var editor = new TopologyEditor(spec.Project);
        editor.AddPoint(spec.Switch(100));
        editor.Save();
        var plan = new ControlPlanner(spec.Project).Resolve(spec.Group);
        Assert.Null(plan.Conflict);
        Assert.Empty(plan.Commands);
        await using var runtime = Simulation.Start(spec.Channels);
        Simulation.Request(runtime, plan, true);
        await Until(() => plan.Channels.All(id => runtime.GetPhase(id) == ChannelPhase.Running));
        Assert.All(spec.Channels[3..], id => Assert.Null(runtime[id].Target));
    }

    [Fact]
    public void TypedContactors_ResolveIndependentlyPerType_IsolateConflicts_AndAffectSameTargets()
    {
        using var spec = new OfflineControlProject();
        var editor = new TopologyEditor(spec.Project);
        var groupOwner = new PointOwner(PointOwnerKind.Control, spec.Group);
        var loadPt = spec.Switch(200).Bind(groupOwner, PointRole.LoadOutputContactor);
        editor.AddPoint(loadPt);
        // 在柜体上绑定辅助接触器，但控制组只包含前 3 层 -> 辅助接触器触发共用冲突，不影响主电源与负载输出。
        editor.AddPoint(spec.Switch(210).Bind(new(PointOwnerKind.Physical, spec.Cabinet), PointRole.AuxiliaryContactor));
        editor.Save();

        var plan1 = new ControlPlanner(spec.Project).Resolve(spec.Group);
        Assert.Null(plan1.Conflict);
        Assert.Equal(["VW102", "VW104", "VW106"], plan1.GetContactor("main_power").Commands.Select(c => c.Point.Address));
        Assert.Equal(["VW200"], plan1.GetContactor("load_output").Commands.Select(c => c.Point.Address));
        Assert.Empty(plan1.GetContactor("input_switch").Commands);
        Assert.Null(plan1.GetContactor("input_switch").Conflict);
        Assert.Contains("共用辅助接触器", plan1.GetContactor("auxiliary").Conflict);
        Assert.Empty(plan1.GetContactor("auxiliary").Commands);

        // 修改次要接触器点位后 SameTargets 必须返回 false。
        editor = new TopologyEditor(spec.Project);
        var currentLoad = editor.GetPoints(spec.Plc).Single(p => p.Role == PointRole.LoadOutputContactor);
        editor.UpdatePoint(currentLoad, currentLoad with { Number = 202 });
        editor.Save();
        var plan2 = new ControlPlanner(spec.Reopen()).Resolve(spec.Group);
        Assert.False(plan1.SameTargets(plan2));
        Assert.Equal(["VW202"], plan2.GetContactor("load_output").Commands.Select(c => c.Point.Address));
    }

    [Fact]
    public void PhysicalTestPowerOnGroupA_DoesNotFlagUnrelatedGroupBAsConflicting()
    {
        using var spec = new OfflineControlProject(power: false);
        var editor = new TopologyEditor(spec.Project);
        for (var i = 0; i < 3; i++)
            editor.AddPoint(spec.Switch(102 + i * 2).Bind(new(PointOwnerKind.Physical, spec.Layers[i]), PointRole.TestPower));
        var groupB = editor.CreateGroup(Control, "B");
        editor.AddToGroup(Control, groupB.Id, spec.Layers[3..]);
        editor.Save();

        var planner = new ControlPlanner(spec.Project);
        var planA = planner.Resolve(spec.Group);
        var planB = planner.Resolve(groupB.Id);
        Assert.Null(planA.Conflict);
        Assert.Equal(["VW102", "VW104", "VW106"], planA.Commands.Select(c => c.Point.Address));
        Assert.Null(planB.Conflict);
        Assert.Empty(planB.Commands);
    }

    private static string[] Addresses(ControlPlan plan)
    {
        Assert.Null(plan.Conflict);
        return [.. plan.Commands.Select(command => command.Point.Address)];
    }

    private static async Task Until(Func<bool> reached)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!reached()) await Task.Delay(10, limit.Token);
    }
}
