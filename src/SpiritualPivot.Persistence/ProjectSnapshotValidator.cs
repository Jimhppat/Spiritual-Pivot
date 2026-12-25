using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>项目内存不可变状态快照。</summary>
internal sealed record ProjectState(
    TopologyTree Tree,
    BarcodeDefaultProfile BarcodeDefaults,
    IReadOnlyList<NodeGroup> ControlGroups,
    IReadOnlyList<NodeGroup> TemperatureZones,
    IReadOnlyList<ChannelTwin> Channels,
    IReadOnlyList<BusDefinition> Buses,
    IReadOnlyList<DeviceDefinition> Devices,
    IReadOnlyList<PlcPoint> Points,
    IReadOnlyList<ChannelBinding> Bindings,
    long Version)
{
    public static ProjectState Create(TopologyTree tree) => new(tree, BarcodeDefaultProfile.Empty, [], [], [], [], [], [], [], Version: 1);
}

/// <summary>项目快照、基线一致性与配置校验。</summary>
internal static class ProjectSnapshotValidator
{
    public static byte[] VerifyPersistedBaseState(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string databaseFilePath,
        string positionsFilePath,
        ProjectState expected)
    {
        var data = SqliteTopologyStore.LoadNodes(connection, transaction, databaseFilePath);
        var (persistedTree, baselineJsonBytes) = AssembleAndValidateTree(data, positionsFilePath);

        if (!HaveSameNodes(expected.Tree, persistedTree))
            throw new InvalidOperationException(
                "当前项目实例状态已过期（磁盘上的拓扑数据已被其他实例或进程修改），请先调用 Reload() 重新加载后再执行写入。");
        if (!HaveSamePositions(expected.Tree, persistedTree))
            throw new InvalidDataException(
                "物理编号 JSON 文件中的物理编号与当前已加载状态不一致，可能已被外部修改，拒绝继续写入。");

        VerifyPersistedExtras(connection, transaction, expected);
        return baselineJsonBytes;
    }

    public static void ValidateImmutableAttributes(TopologyTree baseline, TopologyTree candidate)
    {
        if (candidate.Profile != baseline.Profile)
            throw new InvalidOperationException("禁止更改已创建项目的拓扑层级配置。");

        foreach (var existing in baseline.Nodes)
        {
            if (!candidate.TryGetNode(existing.Id, out var next)) continue;
            if (next.Type != existing.Type)
                throw new InvalidOperationException(
                    $"禁止修改已有节点 {existing.Id:D} 的节点类型：原类型 {existing.Type}，新类型 {next.Type}。");
            if (next.ParentId != existing.ParentId)
                throw new InvalidOperationException(
                    $"当前阶段禁止移动已有节点 {existing.Id:D}：原父节点 {existing.ParentId?.ToString("D") ?? "null"}，新父节点 {next.ParentId?.ToString("D") ?? "null"}。");
            if (existing.Type != NodeType.Project && baseline.GetPosition(existing.Id) != candidate.GetPosition(existing.Id))
                throw new InvalidOperationException(
                    $"禁止修改已有节点 {existing.Id:D} 的物理编号：原编号 {baseline.GetPosition(existing.Id)}，新编号 {candidate.GetPosition(existing.Id)}。");
        }
    }

    public static TopologyTree? TryLoadTree(string databaseFilePath, string positionsFilePath, out SchemaError? error)
    {
        var data = SqliteTopologyStore.TryLoadNodes(databaseFilePath, out error);
        if (data is null) return null;
        var (tree, _) = AssembleAndValidateTree(data, positionsFilePath);
        return tree;
    }

    public static (TopologyTree Tree, byte[] RawJsonBytes) AssembleAndValidateTree(
        SqliteTopologyStore.TopologyData data, string positionsFilePath)
    {
        var (nodes, profile) = data;
        var (jsonProjectId, positions, rawJsonBytes) = PhysicalPositionFile.ReadAndValidateWithBytes(positionsFilePath);

        var roots = nodes.Where(static n => n.Type == NodeType.Project).ToList();
        if (roots.Count != 1)
            throw new InvalidDataException($"项目数据库必须且只能包含一个 Project 根节点，当前数量：{roots.Count}。");
        if (roots[0].Id != jsonProjectId)
            throw new InvalidDataException(
                $"项目数据库与物理编号 JSON 文件不匹配：数据库项目 UUID 为 {roots[0].Id:D}，JSON 中 projectId 为 {jsonProjectId:D}。");

        try { return (TopologyTree.Restore(nodes, positions, profile), rawJsonBytes); }
        catch (InvalidOperationException ex)
        {
            throw new InvalidDataException($"项目拓扑数据与物理编号映射校验失败：{ex.Message}", ex);
        }
    }

    /// <summary>读取拓扑以外的全部配置并校验。</summary>
    public static ProjectState LoadState(string databaseFilePath, TopologyTree tree, long version)
    {
        using var connection = SqliteDatabase.OpenConnection(databaseFilePath, SqliteOpenMode.ReadOnly);
        var defaults = SqliteTopologyStore.LoadBarcodeDefaults(connection, null, tree.Root.Id);
        var controlGroups = SqliteGroupChannelStore.LoadGroups(connection, null, NodeGroupKind.Control);
        var temperatureZones = SqliteGroupChannelStore.LoadGroups(connection, null, NodeGroupKind.TemperatureZone);
        var channels = SqliteGroupChannelStore.LoadChannels(connection, null);
        var buses = SqliteBusDeviceStore.LoadBuses(connection, null);
        var devices = SqliteBusDeviceStore.LoadDevices(connection, null);
        var points = SqlitePointStore.Load(connection, null);
        var bindings = SqliteChannelBindingStore.Load(connection, null);
        try
        {
            NodeGroup.Validate(tree, NodeGroupKind.Control, controlGroups);
            NodeGroup.Validate(tree, NodeGroupKind.TemperatureZone, temperatureZones);
            ChannelTwin.Validate(tree, channels);
            DeviceDefinition.Validate(devices, buses);
            PlcPoint.Validate(points, devices);
            PointBindings.ValidateOwners(points, tree, controlGroups, temperatureZones);
            ChannelBinding.Validate(bindings, channels, devices);
        }
        catch (InvalidOperationException ex) { throw new InvalidDataException($"项目配置非法：{ex.Message}", ex); }

        return new(tree, defaults, controlGroups, temperatureZones, channels, buses, devices, points, bindings, version);
    }

    private static void VerifyPersistedExtras(SqliteConnection connection, SqliteTransaction transaction, ProjectState expected)
    {
        if (SqliteTopologyStore.LoadBarcodeDefaults(connection, transaction, expected.Tree.Root.Id) != expected.BarcodeDefaults)
            throw new InvalidOperationException(
                "当前项目实例状态已过期（磁盘上的条码默认值已被其他实例或进程修改），请先调用 Reload() 重新加载后再执行写入。");
        VerifyPersistedGroups(connection, transaction, NodeGroupKind.Control, expected.ControlGroups);
        VerifyPersistedGroups(connection, transaction, NodeGroupKind.TemperatureZone, expected.TemperatureZones);
        if (!SqliteGroupChannelStore.LoadChannels(connection, transaction).SequenceEqual(expected.Channels))
            throw new InvalidOperationException("当前项目实例状态已过期，磁盘上的通道已发生修改，请重新加载项目后再保存。");
        if (!SqliteBusDeviceStore.LoadBuses(connection, transaction).SequenceEqual(expected.Buses))
            throw new InvalidOperationException("当前项目实例状态已过期，磁盘上的总线已发生修改，请重新加载项目后再保存。");
        if (!SqliteBusDeviceStore.LoadDevices(connection, transaction).SequenceEqual(expected.Devices))
            throw new InvalidOperationException("当前项目实例状态已过期，磁盘上的总线模块已发生修改，请重新加载项目后再保存。");
        if (!SqlitePointStore.Load(connection, transaction).SequenceEqual(expected.Points))
            throw new InvalidOperationException("当前项目实例状态已过期，磁盘上的点位表已发生修改，请重新加载项目后再保存。");
        if (!SqliteChannelBindingStore.Load(connection, transaction).SequenceEqual(expected.Bindings))
            throw new InvalidOperationException("当前项目实例状态已过期，磁盘上的通道映射已发生修改，请重新加载项目后再保存。");
    }

    private static void VerifyPersistedGroups(
        SqliteConnection connection, SqliteTransaction transaction, NodeGroupKind kind, IReadOnlyList<NodeGroup> expected)
    {
        if (!SqliteGroupChannelStore.LoadGroups(connection, transaction, kind).SequenceEqual(expected))
            throw new InvalidOperationException(
                $"当前项目实例状态已过期（磁盘上的{NodeGroup.LabelOf(kind)}已被其他实例或进程修改），请先调用 Reload() 重新加载后再执行写入。");
    }

    private static bool HaveSameNodes(TopologyTree expected, TopologyTree actual)
    {
        if (expected.Profile != actual.Profile || expected.Root.Id != actual.Root.Id || expected.NodeCount != actual.NodeCount)
            return false;

        foreach (var node in expected.Nodes)
        {
            if (!actual.TryGetNode(node.Id, out var actualNode)) return false;
            if (actualNode.ParentId != node.ParentId || actualNode.Type != node.Type ||
                actualNode.BarcodeCount != node.BarcodeCount || !TopologyTree.NameComparer.Equals(actualNode.Name, node.Name))
                return false;
        }

        return true;
    }

    private static bool HaveSamePositions(TopologyTree expected, TopologyTree actual) =>
        expected.Positions.Count == actual.Positions.Count &&
        expected.Positions.All(pair => actual.TryGetPosition(pair.Key, out var pos) && pos == pair.Value);
}
