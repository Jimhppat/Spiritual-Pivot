using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Devices;

/// <summary>同一对象的命令和独立反馈，保留原始触发值。</summary>
public sealed record ControlCommand(string Scope, PlcPoint Point, PlcPoint? Feedback)
{
    public PointPreset Start => PointFunctions.StartOf(Point)!;
    public PointPreset Stop => PointFunctions.StopOf(Point)!;
}

/// <summary>已保存控制组的离线范围，冲突时不输出命令。</summary>
public sealed class ControlPlan
{
    internal ControlPlan(Guid id, string path, IReadOnlyList<TopologyNode> nodes, IEnumerable<Guid> channels,
        IEnumerable<ControlCommand> commands, string? conflict)
    {
        (GroupId, Path, NodeCount, BarcodeTotal) = (id, path, nodes.Count, nodes.Sum(node => node.BarcodeCount));
        Channels = Array.AsReadOnly(channels.ToArray());
        Commands = conflict is null ? Array.AsReadOnly(commands.ToArray()) : [];
        Conflict = conflict;
    }

    public Guid GroupId { get; }
    public string Path { get; }
    public int NodeCount { get; }
    public int BarcodeTotal { get; }
    public IReadOnlyList<Guid> Channels { get; }
    public IReadOnlyList<ControlCommand> Commands { get; }
    public string? Conflict { get; }

    public bool SameTargets(ControlPlan other) => GroupId == other.GroupId && Conflict == other.Conflict &&
        Channels.SequenceEqual(other.Channels) && Commands.SequenceEqual(other.Commands);
}

/// <summary>按逻辑子树和物理回路解析控制范围。</summary>
public sealed class ControlPlanner
{
    private readonly TopologyTree _tree;
    private readonly LogicalTree _groups;
    private readonly ILookup<Guid, Guid> _channels;
    private readonly Dictionary<Guid, PlcPoint> _power;
    private readonly Dictionary<Guid, PlcPoint> _run;
    private readonly Dictionary<PointOwner, PlcPoint> _feedback;
    private readonly Dictionary<Guid, int> _order = [];
    private readonly Dictionary<Guid, int> _leafCounts = [];

    public ControlPlanner(ITopologyProject project)
    {
        _tree = project.SnapshotTree();
        _groups = new(_tree, NodeGroupKind.Control, project.GetControlGroups());
        _channels = project.GetChannels().ToLookup(channel => channel.NodeId, channel => channel.Id);
        var points = project.GetPoints();
        _power = points.Where(p => p.Role == PointRole.TestPower).ToDictionary(p => p.NodeId!.Value);
        _run = points.Where(p => p.Role == PointRole.GroupRun).ToDictionary(p => p.ControlGroupId!.Value);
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
        var roots = _groups.Resolve(groupId).MemberIds.OrderBy(id => _order[id]);
        var nodes = roots.SelectMany(_tree.EnumerateDepthFirst).ToArray();
        var commands = new Dictionary<PointOwner, ControlCommand>();
        var delegated = GroupCommands(groupId, commands);
        var conflict = CheckPower(nodes, delegated, commands);
        return new(groupId, _groups.PathOf(groupId), nodes, nodes.SelectMany(node => _channels[node.Id]),
            commands.Values, conflict);
    }

    // 整组命令接管本分支，跳过它下方的全部命令。
    private HashSet<Guid> GroupCommands(Guid groupId, Dictionary<PointOwner, ControlCommand> commands)
    {
        var delegated = new HashSet<Guid>();
        var branches = new HashSet<Guid>();
        foreach (var group in _groups.Subtree(groupId))
        {
            if (group.ParentId is Guid parent && branches.Contains(parent)) branches.Add(group.Id);
            else if (_run.TryGetValue(group.Id, out var point) && _groups.Resolve(group.Id).MemberIds.Count != 0)
            {
                branches.Add(group.Id);
                commands.Add(point.Owner!, Command(_groups.PathOf(group.Id), point));
            }
            if (branches.Contains(group.Id)) delegated.UnionWith(group.MemberIds);
        }
        return delegated;
    }

    private string? CheckPower(IReadOnlyList<TopologyNode> nodes, HashSet<Guid> delegated,
        Dictionary<PointOwner, ControlCommand> commands)
    {
        if (nodes.Count == 0) return "控制组没有物理成员。";
        if (_power.Count == 0 && commands.Count == 0) return null;
        var covered = new Dictionary<Guid, int>();
        foreach (var node in nodes)
        {
            if (node.ParentId is Guid parent && delegated.Contains(parent)) delegated.Add(node.Id);
            if (delegated.Contains(node.Id) || _tree.GetChildren(node.Id).Count != 0) continue;
            var owners = Ancestors(node).Where(item => _power.ContainsKey(item.Id)).ToArray();
            if (owners.Length == 0) return $"{PathOf(node)} 未绑定测试电源。";
            if (owners.Length > 1) return $"{PathOf(node)} 的测试电源范围重叠，请检查上级和下级绑定。";
            var owner = owners[0];
            var point = _power[owner.Id];
            if (!covered.ContainsKey(owner.Id)) commands.Add(point.Owner!, Command(PathOf(owner), point));
            covered[owner.Id] = covered.GetValueOrDefault(owner.Id) + 1;
        }
        foreach (var (id, count) in covered)
        {
            if (count != _leafCounts[id])
                return $"{PathOf(_tree.GetNode(id))} 共用电源 {_power[id].Address} 只覆盖了部分范围，禁止启动。";
        }
        return null;
    }

    private ControlCommand Command(string scope, PlcPoint point) => new(scope, point, _feedback.GetValueOrDefault(point.Owner!));

    private string PathOf(TopologyNode node) => string.Join(" / ", Ancestors(node).Reverse().Select(item => item.Name));

    private IEnumerable<TopologyNode> Ancestors(TopologyNode node)
    {
        for (var current = node; current.ParentId is Guid parent; current = _tree.GetNode(parent))
            yield return current;
    }
}
