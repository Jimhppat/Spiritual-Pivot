using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Devices;

public enum PointOwnerKind { Physical, Control, TemperatureZone }

public sealed record PointOwner(PointOwnerKind Kind, Guid Id);

/// <summary>点位在所属对象中的用途，独立于页面分类。</summary>
public enum PointRole
{
    None,
    TestPower,
    GroupRun,
    RunFeedback,
    TemperatureTarget,
    TemperatureActual,
    ExhaustStart,
    ExhaustStop,
    LoadOutputContactor,
    InputSwitchContactor,
    AuxiliaryContactor
}

public static class PointBindings
{
    public static string Label(PointRole role) => role switch
    {
        PointRole.None => "未指定",
        PointRole.TestPower => "测试电源使能",
        PointRole.GroupRun => "整组运行命令",
        PointRole.RunFeedback => "运行反馈",
        PointRole.TemperatureTarget => "目标温度",
        PointRole.TemperatureActual => "实际温度",
        PointRole.ExhaustStart => "排风开启阈值",
        PointRole.ExhaustStop => "排风停止阈值",
        PointRole.LoadOutputContactor => "负载输出接触器",
        PointRole.InputSwitchContactor => "输入切换接触器",
        PointRole.AuxiliaryContactor => "辅助接触器",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    public static bool Allows(PointOwnerKind? kind, PointRole role) => role switch
    {
        PointRole.None => true,
        PointRole.TestPower => kind == PointOwnerKind.Physical,
        PointRole.GroupRun => kind == PointOwnerKind.Control,
        PointRole.RunFeedback or PointRole.LoadOutputContactor or PointRole.InputSwitchContactor or PointRole.AuxiliaryContactor =>
            kind is PointOwnerKind.Physical or PointOwnerKind.Control,
        PointRole.TemperatureTarget or PointRole.TemperatureActual or PointRole.ExhaustStart or PointRole.ExhaustStop =>
            kind is PointOwnerKind.TemperatureZone or PointOwnerKind.Physical,
        _ => false
    };

    /// <summary>返回接触器角色对应的内核类型码，非接触器返回空。</summary>
    public static string? ContactorCodeOf(PointRole role) => role switch
    {
        PointRole.TestPower or PointRole.GroupRun => PlcContactorTypes.MainPower.Code,
        PointRole.LoadOutputContactor => PlcContactorTypes.LoadOutput.Code,
        PointRole.InputSwitchContactor => PlcContactorTypes.InputSwitch.Code,
        PointRole.AuxiliaryContactor => PlcContactorTypes.Auxiliary.Code,
        _ => null
    };

    /// <summary>按归属类型与接触器类型码返回对应点位信号角色。</summary>
    public static PointRole RoleForContactor(PointOwnerKind ownerKind, string contactorCode)
    {
        if (ownerKind is not (PointOwnerKind.Physical or PointOwnerKind.Control))
            throw new ArgumentOutOfRangeException(nameof(ownerKind), ownerKind, "接触器仅支持绑定物理节点或控制组。");
        if (contactorCode == PlcContactorTypes.MainPower.Code)
            return ownerKind == PointOwnerKind.Control ? PointRole.GroupRun : PointRole.TestPower;
        if (contactorCode == PlcContactorTypes.LoadOutput.Code) return PointRole.LoadOutputContactor;
        if (contactorCode == PlcContactorTypes.InputSwitch.Code) return PointRole.InputSwitchContactor;
        if (contactorCode == PlcContactorTypes.Auxiliary.Code) return PointRole.AuxiliaryContactor;
        throw new ArgumentOutOfRangeException(nameof(contactorCode), contactorCode, "未知的接触器类型。");
    }

    public static void Validate(PlcPoint point)
    {
        if (point.NodeId.HasValue && (point.ZoneId.HasValue || point.ControlGroupId.HasValue) ||
            point.ZoneId.HasValue && point.ControlGroupId.HasValue)
            throw new InvalidOperationException($"点位 {point.Address} 有多个所属对象。");
        if (!Allows(point.Owner?.Kind, point.Role))
            throw new InvalidOperationException($"点位 {point.Address} 的信号与所属对象不匹配。");
        if (point.PointId is null && (point.Role != PointRole.None || point.NodeId.HasValue || point.ControlGroupId.HasValue))
            throw new InvalidOperationException($"点位 {point.Address} 缺少稳定标识。");
        var error = point.Role switch
        {
            _ when ContactorCodeOf(point.Role) is not null && point.Function != PointFunction.StartStop =>
                "命令点须选择“启停”功能。",
            PointRole.RunFeedback when point.CanWrite || (point.Type != PointType.Bit && PointPresets.TableOf(point).Switch is null) =>
                "运行反馈须为只读位或只读开关量。",
            PointRole.TemperatureActual when point.CanWrite || !IsNumeric(point) =>
                "实际温度须为只读 16 位数值。",
            PointRole.TemperatureTarget or PointRole.ExhaustStart or PointRole.ExhaustStop
                when !point.CanWrite || !IsNumeric(point) || point.Function != PointFunction.TemperatureParameter =>
                "温度设定与阈值须为读写 16 位数值，功能选择“温度参数”。",
            _ => null
        };
        if (error is not null) throw new InvalidOperationException($"点位 {point.Address} {error}");
    }

    public static void ValidateOwners(IEnumerable<PlcPoint> points, TopologyTree tree,
        IReadOnlyList<NodeGroup> controls, IReadOnlyList<NodeGroup> zones)
    {
        var controlIds = controls.Select(group => group.Id).ToHashSet();
        PlcPoint.ValidateZones(points, zones);
        foreach (var point in points)
        {
            if (point.NodeId is Guid node && (!tree.TryGetNode(node, out var target) || target.Type == NodeType.Project))
                throw new InvalidOperationException($"点位 {point.Address} 绑定的物理节点不存在或为项目根节点。");
            if (point.ControlGroupId is Guid group && !controlIds.Contains(group))
                throw new InvalidOperationException($"点位 {point.Address} 绑定的控制组不存在。");
        }
    }

    private static bool IsNumeric(PlcPoint point) => point.HasScale && point.Type is PointType.Int16 or PointType.UInt16;
}
