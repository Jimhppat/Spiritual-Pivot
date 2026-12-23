namespace SpiritualPivot.Kernel.Topology;

/// <summary>控制组：按互斥子树打包节点统一控制。</summary>
public sealed class ControlGroup : IEquatable<ControlGroup>
{
    private readonly HashSet<Guid> _memberSet;

    public ControlGroup(Guid id, string name, IEnumerable<Guid> memberIds)
    {
        if (!TopologyTree.IsValidNodeId(id))
            throw new ArgumentException($"控制组标识必须是合法的 UUID v7：{id:D}。", nameof(id));

        ArgumentNullException.ThrowIfNull(memberIds);

        var members = memberIds.ToArray();
        _memberSet = [.. members];
        if (_memberSet.Count != members.Length)
            throw new ArgumentException("控制组成员不能重复。", nameof(memberIds));

        Array.Sort(members);
        Id = id;
        Name = NormalizeName(name, nameof(name));
        MemberIds = Array.AsReadOnly(members);
    }

    public Guid Id { get; }
    public string Name { get; }

    /// <summary>直接加入本组的节点标识。</summary>
    public IReadOnlyList<Guid> MemberIds { get; }

    public static string NormalizeName(string? name, string paramName = "name")
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("控制组名称不能为空或纯空白。", paramName);

        return name.Trim();
    }

    /// <summary>按物理顺序返回组内子树根标识。</summary>
    public IReadOnlyList<Guid> GetRootIds(TopologyTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);

        var roots = new List<Guid>(MemberIds.Count);
        foreach (var node in tree.EnumerateDepthFirst(tree.Root.Id))
        {
            if (_memberSet.Contains(node.Id)) roots.Add(node.Id);
        }

        return roots.AsReadOnly();
    }

    /// <summary>按前序 DFS 返回本组覆盖的全部节点。</summary>
    public IReadOnlyList<TopologyNode> GetNodes(TopologyTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);

        var nodes = new List<TopologyNode>();
        foreach (var node in tree.EnumerateDepthFirst(tree.Root.Id))
        {
            if (IsCoveredByMember(tree, node.Id)) nodes.Add(node);
        }

        return nodes.AsReadOnly();
    }

    /// <summary>校验控制组标识、名称与互斥成员。</summary>
    public static void Validate(TopologyTree tree, IReadOnlyList<ControlGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(groups);

        var groupIds = new HashSet<Guid>();
        var names = new HashSet<string>(TopologyTree.NameComparer);
        var members = new HashSet<Guid>();
        foreach (var group in groups)
            ValidateGroup(tree, group, groupIds, names, members);

        ValidateNoAncestorOverlap(tree, members);
    }

    /// <summary>移除树中已不存在的成员，保留空组。</summary>
    public static IReadOnlyList<ControlGroup> RemoveMissingMembers(IReadOnlyList<ControlGroup> groups, TopologyTree tree)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(tree);

        ControlGroup[]? result = null;
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            var kept = group.MemberIds.Where(id => tree.TryGetNode(id, out _)).ToArray();
            if (kept.Length == group.MemberIds.Count) continue;

            result ??= [.. groups];
            result[i] = new ControlGroup(group.Id, group.Name, kept);
        }

        return result is null ? groups : Array.AsReadOnly(result);
    }

    public bool Equals(ControlGroup? other) =>
        other is not null &&
        Id == other.Id &&
        TopologyTree.NameComparer.Equals(Name, other.Name) &&
        MemberIds.SequenceEqual(other.MemberIds);

    public override bool Equals(object? obj) => Equals(obj as ControlGroup);

    public override int GetHashCode() => HashCode.Combine(Id, Name, MemberIds.Count);

    private bool IsCoveredByMember(TopologyTree tree, Guid nodeId)
    {
        for (Guid? id = nodeId; id is Guid current; id = tree.GetNode(current).ParentId)
        {
            if (_memberSet.Contains(current)) return true;
        }

        return false;
    }

    private static void ValidateGroup(
        TopologyTree tree,
        ControlGroup group,
        HashSet<Guid> groupIds,
        HashSet<string> names,
        HashSet<Guid> members)
    {
        if (group is null) throw new InvalidOperationException("控制组列表中不能包含空项。");
        if (!groupIds.Add(group.Id)) throw new InvalidOperationException($"控制组标识重复：{group.Id:D}。");
        if (!names.Add(group.Name)) throw new InvalidOperationException($"控制组名称重复：\"{group.Name}\"。");

        foreach (var memberId in group.MemberIds)
        {
            if (!tree.TryGetNode(memberId, out var node))
                throw new InvalidOperationException($"控制组 \"{group.Name}\" 的成员节点不存在：{memberId:D}。");
            if (node.Type == NodeType.Project)
                throw new InvalidOperationException($"项目根节点不能加入控制组 \"{group.Name}\"。");
            if (!members.Add(memberId))
                throw new InvalidOperationException($"节点 {memberId:D} 同时属于多个控制组。");
        }
    }

    private static void ValidateNoAncestorOverlap(TopologyTree tree, HashSet<Guid> members)
    {
        foreach (var memberId in members)
        {
            for (var parentId = tree.GetNode(memberId).ParentId; parentId is Guid id; parentId = tree.GetNode(id).ParentId)
            {
                if (members.Contains(id))
                    throw new InvalidOperationException($"节点 {memberId:D} 已随上级节点 {id:D} 打包进控制组，不能再单独分组。");
            }
        }
    }
}
