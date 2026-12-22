namespace SpiritualPivot.Kernel.Topology;

/// <summary>
/// 控制组：把若干拓扑节点连同各自的整棵子树打包，以便一起控制。
/// 成员只记录直接加入的节点，后代随之属于该组；各成员子树互不重叠，因此每个节点至多属于一个控制组。
/// </summary>
public sealed class ControlGroup : IEquatable<ControlGroup>
{
    private readonly HashSet<Guid> _memberSet;

    public ControlGroup(Guid id, string name, IEnumerable<Guid> memberIds)
    {
        if (!TopologyTree.IsValidNodeId(id))
        {
            throw new ArgumentException($"控制组标识必须是合法的 UUID v7：{id:D}。", nameof(id));
        }

        ArgumentNullException.ThrowIfNull(memberIds);

        var members = memberIds.ToArray();
        _memberSet = [.. members];
        if (_memberSet.Count != members.Length)
        {
            throw new ArgumentException("控制组成员不能重复。", nameof(memberIds));
        }

        // 成员按标识排序保存，比较与持久化结果不受加入顺序影响。
        Array.Sort(members);
        Id = id;
        Name = NormalizeName(name, nameof(name));
        MemberIds = Array.AsReadOnly(members);
    }

    public Guid Id { get; }

    public string Name { get; }

    /// <summary>
    /// 直接加入本组的节点，不含随之打包的后代。
    /// </summary>
    public IReadOnlyList<Guid> MemberIds { get; }

    public static string NormalizeName(string? name, string paramName = "name")
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("控制组名称不能为空或纯空白。", paramName);
        }

        return name.Trim();
    }

    /// <summary>
    /// 组内每棵子树的根节点（即直接成员），按项目树中的物理顺序排列，作为扫码等按组操作的起点。
    /// </summary>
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

    /// <summary>
    /// 按前序深度优先顺序返回本组覆盖的全部节点，即每个成员及其整棵子树。
    /// </summary>
    public IReadOnlyList<TopologyNode> GetNodes(TopologyTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);

        var nodes = new List<TopologyNode>();
        foreach (var node in tree.EnumerateDepthFirst(tree.Root.Id))
        {
            for (Guid? id = node.Id; id is Guid current; id = tree.GetNode(current).ParentId)
            {
                if (_memberSet.Contains(current))
                {
                    nodes.Add(node);
                    break;
                }
            }
        }

        return nodes.AsReadOnly();
    }

    /// <summary>
    /// 校验控制组与拓扑树一致：组标识与名称唯一；成员是树中的非根节点；成员之间不能重复或互为上下级。
    /// </summary>
    public static void Validate(TopologyTree tree, IReadOnlyList<ControlGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(groups);

        var groupIds = new HashSet<Guid>();
        var names = new HashSet<string>(TopologyTree.NameComparer);
        var members = new HashSet<Guid>();
        foreach (var group in groups)
        {
            if (group is null)
            {
                throw new InvalidOperationException("控制组列表中不能包含空项。");
            }

            if (!groupIds.Add(group.Id))
            {
                throw new InvalidOperationException($"控制组标识重复：{group.Id:D}。");
            }

            if (!names.Add(group.Name))
            {
                throw new InvalidOperationException($"控制组名称重复：\"{group.Name}\"。");
            }

            foreach (var memberId in group.MemberIds)
            {
                if (!tree.TryGetNode(memberId, out var node))
                {
                    throw new InvalidOperationException($"控制组 \"{group.Name}\" 的成员节点不存在：{memberId:D}。");
                }

                if (node.Type == NodeType.Project)
                {
                    throw new InvalidOperationException($"项目根节点不能加入控制组 \"{group.Name}\"。");
                }

                if (!members.Add(memberId))
                {
                    throw new InvalidOperationException($"节点 {memberId:D} 同时属于多个控制组。");
                }
            }
        }

        foreach (var memberId in members)
        {
            for (var parentId = tree.GetNode(memberId).ParentId; parentId is Guid id; parentId = tree.GetNode(id).ParentId)
            {
                if (members.Contains(id))
                {
                    throw new InvalidOperationException(
                        $"节点 {memberId:D} 已随上级节点 {id:D} 打包进控制组，不能再单独分组。");
                }
            }
        }
    }

    /// <summary>
    /// 去掉树中已不存在的成员，用于节点被删除后同步控制组；组本身保留。没有变化时返回原列表。
    /// </summary>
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
}
