using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>拓扑编辑会话中同一用途的分组草稿。</summary>
internal sealed class NodeGroupDraft
{
    private readonly NodeGroupKind _kind;
    private readonly string _label;
    private readonly TopologyTree _snapshot;
    private readonly List<NodeGroup> _groups;

    public NodeGroupDraft(NodeGroupKind kind, TopologyTree snapshot, IReadOnlyList<NodeGroup> initial)
    {
        _kind = kind;
        _label = NodeGroup.LabelOf(kind);
        _snapshot = snapshot;
        _groups = [.. initial];
        NodeGroup.Validate(_snapshot, kind, _groups);
    }

    public IReadOnlyList<NodeGroup> Groups => [.. _groups];

    public LogicalTree Tree => new(_snapshot, _kind, _groups);

    public NodeGroup Create(string? name, Guid? parentId = null)
    {
        var groupName = name is null ? NextName() : NodeGroup.NormalizeName(_kind, name, nameof(name));
        EnsureNameAvailable(groupName, exceptGroupId: null);
        var group = new NodeGroup(_kind, Guid.CreateVersion7(), groupName, [], parentId);
        if (parentId is not null) NodeGroup.Validate(_snapshot, _kind, [.. _groups, group]);
        _groups.Add(group);
        return group;
    }

    public bool Move(Guid groupId, Guid? parentId)
    {
        var index = GetIndex(groupId);
        if (_groups[index].ParentId == parentId) return false;
        var candidate = _groups.ToArray();
        candidate[index] = candidate[index].WithParent(parentId);
        NodeGroup.Validate(_snapshot, _kind, candidate);
        _groups[index] = candidate[index];
        return true;
    }

    public bool Rename(Guid groupId, string name)
    {
        var index = GetIndex(groupId);
        var group = _groups[index];
        var groupName = NodeGroup.NormalizeName(_kind, name, nameof(name));
        if (TopologyTree.NameComparer.Equals(group.Name, groupName)) return false;

        EnsureNameAvailable(groupName, groupId);
        _groups[index] = group.With(groupName, group.MemberIds);
        return true;
    }

    public void Delete(Guid groupId)
    {
        RequireLeaf(groupId);
        _groups.RemoveAt(GetIndex(groupId));
    }

    private void RequireLeaf(Guid groupId)
    {
        if (_groups.Any(group => group.ParentId == groupId))
            throw new InvalidOperationException($"请先移出下级{_label}，再操作当前{_label}。");
    }

    public int AddNodes(Guid groupId, IEnumerable<Guid> nodeIds)
    {
        RequireLeaf(groupId);
        var targetIndex = GetIndex(groupId);
        var targets = nodeIds.Distinct().Select(_snapshot.GetNode).ToArray();
        if (targets.Any(static node => node.Type == NodeType.Project))
            throw new ArgumentException($"项目根节点不能加入{_label}。", nameof(nodeIds));

        var added = CollectNewMembers(targetIndex, targets);
        if (added.Count == 0) return 0;

        var absorbed = added.SelectMany(_snapshot.EnumerateDepthFirst).Select(static n => n.Id).ToHashSet();
        for (var i = 0; i < _groups.Count; i++)
        {
            var group = _groups[i];
            var members = group.MemberIds.Where(id => !absorbed.Contains(id));
            if (i == targetIndex) members = members.Concat(added);
            _groups[i] = group.With(group.Name, members);
        }

        return added.Count;
    }

    public int RemoveNodes(IEnumerable<Guid> nodeIds)
    {
        var targets = nodeIds.Distinct().Select(_snapshot.GetNode).ToArray();
        var owners = GetOwners();
        var removed = targets.Where(node => owners.ContainsKey(node.Id)).Select(static n => n.Id).ToHashSet();
        foreach (var node in targets)
        {
            if (removed.Contains(node.Id)) continue;
            if (FindCoveringNode(node.ParentId, owners.ContainsKey) is Guid ancestorId && !removed.Contains(ancestorId))
                throw new InvalidOperationException(
                    $"{DescribeNode(node.Id)} 随 {DescribeNode(ancestorId)} 属于{_groups[owners[ancestorId]].Name}，请移出 {DescribeNode(ancestorId)}。");
        }

        if (removed.Count == 0) return 0;

        for (var i = 0; i < _groups.Count; i++)
        {
            var group = _groups[i];
            if (group.MemberIds.Any(removed.Contains))
                _groups[i] = group.With(group.Name, group.MemberIds.Where(id => !removed.Contains(id)));
        }

        return removed.Count;
    }

    public NodeGroup? FindByNode(Guid nodeId)
    {
        _snapshot.GetNode(nodeId);
        var owners = GetOwners();
        return FindCoveringNode(nodeId, owners.ContainsKey) is Guid memberId ? _groups[owners[memberId]] : null;
    }

    public IReadOnlyList<TopologyNode> GetNodes(Guid groupId) => Tree.Resolve(groupId).GetNodes(_snapshot);

    public void PruneMissing()
    {
        var pruned = NodeGroup.RemoveMissingMembers(_groups, _snapshot);
        if (ReferenceEquals(pruned, _groups)) return;
        _groups.Clear();
        _groups.AddRange(pruned);
    }

    private List<Guid> CollectNewMembers(int targetIndex, TopologyNode[] targets)
    {
        var owners = GetOwners();
        var requested = targets.Select(static node => node.Id).ToHashSet();
        var added = new List<Guid>();
        foreach (var node in targets)
        {
            if (FindCoveringNode(node.ParentId, requested.Contains) is not null) continue;
            if (owners.TryGetValue(node.Id, out var ownerIndex) && ownerIndex == targetIndex) continue;

            if (FindCoveringNode(node.ParentId, owners.ContainsKey) is Guid ancestorId)
            {
                if (owners[ancestorId] == targetIndex) continue;
                throw new InvalidOperationException(
                    $"{DescribeNode(node.Id)} 已随 {DescribeNode(ancestorId)} 属于{_groups[owners[ancestorId]].Name}，请先将 {DescribeNode(ancestorId)} 移出该{_label}。");
            }

            added.Add(node.Id);
        }

        return added;
    }

    private int GetIndex(Guid groupId)
    {
        var index = _groups.FindIndex(group => group.Id == groupId);
        return index >= 0 ? index : throw new KeyNotFoundException($"未找到指定{_label}：{groupId:D}。");
    }

    private Dictionary<Guid, int> GetOwners()
    {
        var owners = new Dictionary<Guid, int>();
        for (var i = 0; i < _groups.Count; i++)
        {
            foreach (var memberId in _groups[i].MemberIds) owners.Add(memberId, i);
        }

        return owners;
    }

    private Guid? FindCoveringNode(Guid? startId, Func<Guid, bool> matches)
    {
        for (var id = startId; id is Guid current; id = _snapshot.GetNode(current).ParentId)
        {
            if (matches(current)) return current;
        }

        return null;
    }

    private void EnsureNameAvailable(string name, Guid? exceptGroupId)
    {
        if (_groups.Any(g => g.Id != exceptGroupId && TopologyTree.NameComparer.Equals(g.Name, name)))
            throw new InvalidOperationException($"已存在同名{_label} \"{name}\"。");
    }

    private string NextName()
    {
        var names = _groups.Select(static group => group.Name).ToHashSet(TopologyTree.NameComparer);
        for (var sequence = 1; ; sequence++)
        {
            var name = $"{_label}{sequence:D2}";
            if (!names.Contains(name)) return name;
        }
    }

    private string DescribeNode(Guid nodeId)
    {
        var names = new Stack<string>();
        for (var node = _snapshot.GetNode(nodeId); node.ParentId is Guid parentId; node = _snapshot.GetNode(parentId))
            names.Push(node.Name);
        return string.Join("/", names);
    }
}
