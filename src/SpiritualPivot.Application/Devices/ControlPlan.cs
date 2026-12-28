using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Devices;

/// <summary>同一对象的命令和独立反馈，保留原始触发值。</summary>
public sealed record ControlCommand(string Scope, PlcPoint Point, PlcPoint? Feedback)
{
    public PointPreset Start => PointFunctions.StartOf(Point)!;
    public PointPreset Stop => PointFunctions.StopOf(Point)!;
}

/// <summary>控制组内某一类型接触器的解析结果与冲突说明。</summary>
public sealed record ContactorResolution(string ContactorCode, IReadOnlyList<ControlCommand> Commands, string? Conflict);

/// <summary>控制组物理范围内的单个拓扑节点元数据。</summary>
public sealed record ControlScopeNode(Guid NodeId, Guid? ParentId, string Path, bool IsLeaf);

/// <summary>已保存控制组的离线范围，按接触器类型输出命令。</summary>
public sealed class ControlPlan
{
    internal ControlPlan(Guid id, string path, IEnumerable<Guid> cabinets, IReadOnlyList<TopologyNode> nodes,
        IReadOnlyList<ControlScopeNode> scopeNodes, IEnumerable<Guid> channels,
        IReadOnlyDictionary<string, ContactorResolution> contactors)
    {
        (GroupId, Path, NodeCount, BarcodeTotal) = (id, path, nodes.Count, nodes.Sum(node => node.BarcodeCount));
        CabinetIds = Array.AsReadOnly(cabinets.ToArray());
        Nodes = scopeNodes;
        Channels = Array.AsReadOnly(channels.ToArray());
        Contactors = contactors;
        var main = GetContactor(PlcContactorTypes.MainPower.Code);
        Commands = main.Commands;
        Conflict = main.Conflict;
    }

    public Guid GroupId { get; }
    public string Path { get; }

    /// <summary>成员所在的柜体，没有成员时为空。</summary>
    public IReadOnlyList<Guid> CabinetIds { get; }
    public int NodeCount { get; }
    public int BarcodeTotal { get; }
    public IReadOnlyList<ControlScopeNode> Nodes { get; }
    public IReadOnlyList<Guid> Channels { get; }
    public IReadOnlyDictionary<string, ContactorResolution> Contactors { get; }
    public IReadOnlyList<ControlCommand> Commands { get; }
    public string? Conflict { get; }

    public ContactorResolution GetContactor(string contactorCode) =>
        Contactors.TryGetValue(contactorCode, out var resolution) ? resolution : new(contactorCode, [], null);

    public bool SameTargets(ControlPlan other) =>
        GroupId == other.GroupId && Conflict == other.Conflict && Channels.SequenceEqual(other.Channels)
        && PlcContactorTypes.All.All(ct =>
        {
            var a = GetContactor(ct.Code);
            var b = other.GetContactor(ct.Code);
            return a.Conflict == b.Conflict && a.Commands.SequenceEqual(b.Commands);
        });
}

/// <summary>按逻辑子树、物理回路与接触器类型解析控制范围。</summary>
public sealed class ControlPlanner
{
    private readonly TopologyTree _tree;
    private readonly LogicalTree _groups;
    private readonly ILookup<Guid, Guid> _channels;
    private readonly Dictionary<string, Dictionary<Guid, PlcPoint>> _physicalByType = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<Guid, PlcPoint>> _controlByType = new(StringComparer.Ordinal);
    private readonly Dictionary<PointOwner, PlcPoint> _feedback;
    private readonly Dictionary<Guid, int> _order = [];
    private readonly Dictionary<Guid, int> _leafCounts = [];

    public ControlPlanner(ITopologyProject project)
    {
        _tree = project.SnapshotTree();
        _groups = new(_tree, NodeGroupKind.Control, project.GetControlGroups());
        _channels = project.GetChannels().ToLookup(channel => channel.NodeId, channel => channel.Id);
        var points = project.GetPoints();
        IndexContactors(points);
        _feedback = points.Where(p => p.Role == PointRole.RunFeedback).ToDictionary(p => p.Owner!);
        var physical = _tree.EnumerateDepthFirst(_tree.Root.Id).ToArray();
        for (var index = physical.Length - 1; index >= 0; index--)
        {
            var node = physical[index];
            _order.Add(node.Id, index);
            var children = _tree.GetChildren(node.Id);
            _leafCounts[node.Id] = children.Count == 0 ? 1 : children.Sum(child => _leafCounts[child.Id]);
        }
    }

    public IReadOnlyList<ControlPlan> All() => [.. _groups.Ordered.Select(item => Resolve(item.Group.Id))];

    public ControlPlan Resolve(Guid groupId)
    {
        // 成员互斥，只遍历当前组的物理子树。
        var roots = _groups.Resolve(groupId).MemberIds.OrderBy(id => _order[id]).ToArray();
        var nodes = roots.SelectMany(_tree.EnumerateDepthFirst).ToArray();
        var scopeNodes = Array.AsReadOnly(nodes.Select(node => new ControlScopeNode(
            node.Id, node.ParentId, PathOf(node), _tree.GetChildren(node.Id).Count == 0)).ToArray());
        var contactors = new Dictionary<string, ContactorResolution>(StringComparer.Ordinal);
        foreach (var ct in PlcContactorTypes.All)
            contactors[ct.Code] = ResolveContactor(groupId, nodes, ct);

        var cabinets = roots.Select(id => _tree.GetCabinet(id).Id).Distinct();
        return new(groupId, _groups.PathOf(groupId), cabinets, nodes, scopeNodes,
            nodes.SelectMany(node => _channels[node.Id]), contactors);
    }

    private void IndexContactors(IReadOnlyList<PlcPoint> points)
    {
        foreach (var ct in PlcContactorTypes.All)
        {
            _physicalByType[ct.Code] = [];
            _controlByType[ct.Code] = [];
        }
        foreach (var point in points)
        {
            if (PointBindings.ContactorCodeOf(point.Role) is not { } code) continue;
            if (point.NodeId is Guid nodeId) _physicalByType[code][nodeId] = point;
            else if (point.ControlGroupId is Guid groupId) _controlByType[code][groupId] = point;
        }
    }

    private ContactorResolution ResolveContactor(Guid groupId, IReadOnlyList<TopologyNode> nodes, PlcContactorType ct)
    {
        var commands = new Dictionary<PointOwner, ControlCommand>();
        var delegated = GroupCommands(groupId, _controlByType[ct.Code], commands);
        var conflict = CheckPhysical(nodes, delegated, _physicalByType[ct.Code], commands, ct);
        return new(ct.Code, conflict is null ? Array.AsReadOnly(commands.Values.ToArray()) : [], conflict);
    }

    // 整组命令接管本分支，跳过它下方的全部命令。
    private HashSet<Guid> GroupCommands(
        Guid groupId, Dictionary<Guid, PlcPoint> controlMap, Dictionary<PointOwner, ControlCommand> commands)
    {
        var delegated = new HashSet<Guid>();
        var branches = new HashSet<Guid>();
        foreach (var group in _groups.Subtree(groupId))
        {
            if (group.ParentId is Guid parent && branches.Contains(parent)) branches.Add(group.Id);
            else if (controlMap.TryGetValue(group.Id, out var point) && _groups.Resolve(group.Id).MemberIds.Count != 0)
            {
                branches.Add(group.Id);
                commands.Add(point.Owner!, Command(_groups.PathOf(group.Id), point));
            }
            if (branches.Contains(group.Id)) delegated.UnionWith(group.MemberIds);
        }
        return delegated;
    }

    private string? CheckPhysical(
        IReadOnlyList<TopologyNode> nodes,
        HashSet<Guid> delegated,
        Dictionary<Guid, PlcPoint> physicalMap,
        Dictionary<PointOwner, ControlCommand> commands,
        PlcContactorType ct)
    {
        var isMain = ct.Code == PlcContactorTypes.MainPower.Code;
        if (nodes.Count == 0) return isMain ? "控制组没有物理成员。" : null;
        if (physicalMap.Count == 0 && commands.Count == 0) return null;

        var uncovered = CollectUncoveredLeaves(nodes, delegated);
        if (commands.Count == 0 && uncovered.All(leaf => !Ancestors(leaf).Any(a => physicalMap.ContainsKey(a.Id))))
            return null;

        var covered = new Dictionary<Guid, int>();
        foreach (var leaf in uncovered)
        {
            var owners = Ancestors(leaf).Where(item => physicalMap.ContainsKey(item.Id)).ToArray();
            if (owners.Length == 0) return isMain ? $"{PathOf(leaf)} 未绑定测试电源。" : $"{PathOf(leaf)} 未绑定{ct.Label}。";
            if (owners.Length > 1)
                return isMain ? $"{PathOf(leaf)} 的测试电源范围重叠，请检查上级和下级绑定。" : $"{PathOf(leaf)} 的{ct.Label}范围重叠，请检查上级和下级绑定。";
            var owner = owners[0];
            var point = physicalMap[owner.Id];
            if (!covered.ContainsKey(owner.Id)) commands.Add(point.Owner!, Command(PathOf(owner), point));
            covered[owner.Id] = covered.GetValueOrDefault(owner.Id) + 1;
        }
        foreach (var (id, count) in covered)
        {
            if (count != _leafCounts[id])
                return isMain
                    ? $"{PathOf(_tree.GetNode(id))} 共用电源 {physicalMap[id].Address} 只覆盖了部分范围，禁止启动。"
                    : $"{PathOf(_tree.GetNode(id))} 共用{ct.Label} {physicalMap[id].Address} 只覆盖了部分范围，禁止启动。";
        }
        return null;
    }

    private List<TopologyNode> CollectUncoveredLeaves(IReadOnlyList<TopologyNode> nodes, HashSet<Guid> delegated)
    {
        var leaves = new List<TopologyNode>();
        foreach (var node in nodes)
        {
            if (node.ParentId is Guid parent && delegated.Contains(parent)) delegated.Add(node.Id);
            if (!delegated.Contains(node.Id) && _tree.GetChildren(node.Id).Count == 0) leaves.Add(node);
        }
        return leaves;
    }

    private ControlCommand Command(string scope, PlcPoint point) => new(scope, point, _feedback.GetValueOrDefault(point.Owner!));

    private string PathOf(TopologyNode node) => string.Join(" / ", Ancestors(node).Reverse().Select(item => item.Name));

    private IEnumerable<TopologyNode> Ancestors(TopologyNode node)
    {
        for (var current = node; current.ParentId is Guid parent; current = _tree.GetNode(parent))
            yield return current;
    }
}
