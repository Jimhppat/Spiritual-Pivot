namespace SpiritualPivot.Kernel.Topology;

/// <summary>节点分组的用途，不同用途互不影响。</summary>
public enum NodeGroupKind
{
    Control,
    TemperatureZone
}

/// <summary>节点分组：同一用途下按互斥子树打包节点。</summary>
public sealed class NodeGroup : IEquatable<NodeGroup>
{
    private readonly HashSet<Guid> _memberSet;

    public NodeGroup(NodeGroupKind kind, Guid id, string name, IEnumerable<Guid> memberIds)
        : this(kind, id, name, memberIds, null) { }

    public NodeGroup(NodeGroupKind kind, Guid id, string name, IEnumerable<Guid> memberIds, Guid? parentId)
    {
        if (!TopologyTree.IsValidNodeId(id))
            throw new ArgumentException($"{LabelOf(kind)}标识必须是合法的 UUID v7：{id:D}。", nameof(id));

        ArgumentNullException.ThrowIfNull(memberIds);

        var members = memberIds.ToArray();
        _memberSet = [.. members];
        if (_memberSet.Count != members.Length)
            throw new ArgumentException($"{LabelOf(kind)}成员不能重复。", nameof(memberIds));

        Array.Sort(members);
        Kind = kind;
        Id = id;
        ParentId = parentId;
        Name = NormalizeName(kind, name, nameof(name));
        MemberIds = Array.AsReadOnly(members);
    }

    public NodeGroupKind Kind { get; }
    public Guid Id { get; }
    public Guid? ParentId { get; }
    public string Name { get; }

    /// <summary>直接加入本组的节点标识。</summary>
    public IReadOnlyList<Guid> MemberIds { get; }

    /// <summary>用途的显示名称。</summary>
    public static string LabelOf(NodeGroupKind kind) => kind switch
    {
        NodeGroupKind.Control => "控制组",
        NodeGroupKind.TemperatureZone => "温区",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知的分组用途。")
    };

    /// <summary>同一分组换成新的名称或成员。</summary>
    public NodeGroup With(string name, IEnumerable<Guid> memberIds) => new(Kind, Id, name, memberIds, ParentId);

    public NodeGroup WithParent(Guid? parentId) => new(Kind, Id, Name, MemberIds, parentId);

    public static string NormalizeName(NodeGroupKind kind, string? name, string paramName = "name")
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException($"{LabelOf(kind)}名称不能为空或纯空白。", paramName);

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

    /// <summary>校验同一用途分组的标识、名称与互斥成员。</summary>
    public static void Validate(TopologyTree tree, NodeGroupKind kind, IReadOnlyList<NodeGroup> groups) =>
        _ = new LogicalTree(tree, kind, groups);

    internal static void ValidateMembers(TopologyTree tree, NodeGroupKind kind, IReadOnlyList<NodeGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(groups);

        var groupIds = new HashSet<Guid>();
        var names = new HashSet<string>(TopologyTree.NameComparer);
        var members = new HashSet<Guid>();
        foreach (var group in groups)
            ValidateGroup(tree, kind, group, groupIds, names, members);

        ValidateNoAncestorOverlap(tree, kind, members);
    }

    /// <summary>移除树中已不存在的成员，保留空组。</summary>
    public static IReadOnlyList<NodeGroup> RemoveMissingMembers(IReadOnlyList<NodeGroup> groups, TopologyTree tree)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(tree);

        NodeGroup[]? result = null;
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            var kept = group.MemberIds.Where(id => tree.TryGetNode(id, out _)).ToArray();
            if (kept.Length == group.MemberIds.Count) continue;

            result ??= [.. groups];
            result[i] = group.With(group.Name, kept);
        }

        return result is null ? groups : Array.AsReadOnly(result);
    }

    public bool Equals(NodeGroup? other) =>
        other is not null &&
        Kind == other.Kind &&
        Id == other.Id &&
        ParentId == other.ParentId &&
        TopologyTree.NameComparer.Equals(Name, other.Name) &&
        MemberIds.SequenceEqual(other.MemberIds);

    public override bool Equals(object? obj) => Equals(obj as NodeGroup);

    public override int GetHashCode() => HashCode.Combine(Kind, Id, ParentId, Name, MemberIds.Count);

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
        NodeGroupKind kind,
        NodeGroup group,
        HashSet<Guid> groupIds,
        HashSet<string> names,
        HashSet<Guid> members)
    {
        var label = LabelOf(kind);
        if (group is null) throw new InvalidOperationException($"{label}列表中不能包含空项。");
        if (group.Kind != kind) throw new InvalidOperationException($"\"{group.Name}\" 不是{label}。");
        if (!groupIds.Add(group.Id)) throw new InvalidOperationException($"{label}标识重复：{group.Id:D}。");
        if (!names.Add(group.Name)) throw new InvalidOperationException($"{label}名称重复：\"{group.Name}\"。");

        foreach (var memberId in group.MemberIds)
        {
            if (!tree.TryGetNode(memberId, out var node))
                throw new InvalidOperationException($"{label} \"{group.Name}\" 的成员节点不存在：{memberId:D}。");
            if (node.Type == NodeType.Project)
                throw new InvalidOperationException($"项目根节点不能加入{label} \"{group.Name}\"。");
            if (!members.Add(memberId))
                throw new InvalidOperationException($"节点 {memberId:D} 同时属于多个{label}。");
        }
    }

    private static void ValidateNoAncestorOverlap(TopologyTree tree, NodeGroupKind kind, HashSet<Guid> members)
    {
        foreach (var memberId in members)
        {
            for (var parentId = tree.GetNode(memberId).ParentId; parentId is Guid id; parentId = tree.GetNode(id).ParentId)
            {
                if (members.Contains(id))
                    throw new InvalidOperationException($"节点 {memberId:D} 已随上级节点 {id:D} 打包进{LabelOf(kind)}，不能再单独分组。");
            }
        }
    }
}
