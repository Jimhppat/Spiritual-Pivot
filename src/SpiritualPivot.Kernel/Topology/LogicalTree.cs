namespace SpiritualPivot.Kernel.Topology;

/// <summary>同一用途的分区树，末级引用物理子树。</summary>
public sealed class LogicalTree
{
    private readonly Dictionary<Guid, int> _positions = [];
    private readonly List<(NodeGroup Group, int Depth)> _ordered = [];

    public LogicalTree(TopologyTree physical, NodeGroupKind kind, IReadOnlyList<NodeGroup> groups)
    {
        NodeGroup.ValidateMembers(physical, kind, groups);
        var children = groups.ToLookup(group => group.ParentId);
        var ids = groups.Select(group => group.Id).ToHashSet();
        foreach (var group in groups)
        {
            if (group.ParentId is Guid parent && !ids.Contains(parent))
                throw new InvalidOperationException($"{NodeGroup.LabelOf(kind)}“{group.Name}”的上级不存在。");
            if (children.Contains(group.Id) && group.MemberIds.Count > 0)
                throw new InvalidOperationException($"“{group.Name}”已有物理成员，不能再包含下级分区。");
        }

        // 迭代遍历，避免层级过深耗尽调用栈。
        var pending = new Stack<(NodeGroup Group, int Depth)>();
        foreach (var root in children[null].Reverse()) pending.Push((root, 0));
        while (pending.TryPop(out var item))
        {
            _positions.Add(item.Group.Id, _ordered.Count);
            _ordered.Add(item);
            foreach (var child in children[item.Group.Id].Reverse()) pending.Push((child, item.Depth + 1));
        }

        if (_ordered.Count != groups.Count)
            throw new InvalidOperationException($"{NodeGroup.LabelOf(kind)}上级关系形成循环。");
        Ordered = _ordered.AsReadOnly();
    }

    public IReadOnlyList<(NodeGroup Group, int Depth)> Ordered { get; }

    public string PathOf(Guid id)
    {
        var path = new Stack<string>();
        for (Guid? current = id; current is Guid key;)
        {
            var group = _ordered[IndexOf(key)].Group;
            path.Push(group.Name);
            current = group.ParentId;
        }
        return string.Join(" / ", path);
    }

    public bool HasChildren(Guid id)
    {
        var i = IndexOf(id);
        return i + 1 < _ordered.Count && _ordered[i + 1].Depth > _ordered[i].Depth;
    }

    public IEnumerable<NodeGroup> Subtree(Guid id)
    {
        var start = IndexOf(id);
        yield return _ordered[start].Group;
        for (var i = start + 1; i < _ordered.Count && _ordered[i].Depth > _ordered[start].Depth; i++)
            yield return _ordered[i].Group;
    }

    /// <summary>汇总物理成员，保留所选分区的身份。</summary>
    public NodeGroup Resolve(Guid id)
    {
        var group = _ordered[IndexOf(id)].Group;
        return new NodeGroup(group.Kind, id, group.Name, Subtree(id).SelectMany(item => item.MemberIds));
    }

    private int IndexOf(Guid id) => _positions.TryGetValue(id, out var index)
        ? index : throw new KeyNotFoundException($"未找到逻辑分区 {id:D}。");
}
