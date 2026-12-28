using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace SpiritualPivot.Kernel.Topology;

/// <summary>单根多叉物理拓扑树。</summary>
public sealed class TopologyTree
{
    public const int MaxChildrenPerNode = 128;
    public const int MinPosition = 1;
    public const int MaxPosition = MaxChildrenPerNode;
    public const int MaxBarcodesPerNode = 64;

    public static readonly StringComparison NameComparison = StringComparison.Ordinal;
    public static readonly StringComparer NameComparer = StringComparer.Ordinal;

    private readonly Dictionary<Guid, TopologyNode> _nodes;
    private readonly Dictionary<Guid, List<Guid>> _childrenByParent;
    private readonly Dictionary<Guid, int> _positions;
    private readonly ReadOnlyDictionary<Guid, int> _readOnlyPositions;

    private TopologyTree(
        TopologyNode root,
        TopologyProfile profile,
        Dictionary<Guid, TopologyNode> nodes,
        Dictionary<Guid, List<Guid>> childrenByParent,
        Dictionary<Guid, int> positions)
    {
        Root = root;
        Profile = profile;
        _nodes = nodes;
        _childrenByParent = childrenByParent;
        _positions = positions;
        _readOnlyPositions = new ReadOnlyDictionary<Guid, int>(_positions);
    }

    public TopologyNode Root { get; }
    public TopologyProfile Profile { get; }
    public int NodeCount => _nodes.Count;
    public IReadOnlyCollection<TopologyNode> Nodes => _nodes.Values;
    public IReadOnlyDictionary<Guid, int> Positions => _readOnlyPositions;

    public static NodeType? GetAllowedChildType(NodeType parentType) =>
        TopologyProfile.Full.GetAllowedChildType(parentType);

    public static bool CanHaveChildType(NodeType parentType, NodeType childType) =>
        TopologyProfile.Full.CanHaveChildType(parentType, childType);

    public static string NormalizeName(string? name, string paramName = "name")
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("节点名称不能为空或纯空白。", paramName);

        return name.Trim();
    }

    /// <summary>校验 RFC 9562 UUID v7 标识。</summary>
    public static bool IsValidNodeId(Guid id) =>
        id != Guid.Empty && id.Version == 7 && id.Variant is >= 8 and <= 11;

    public static void ValidateBarcodeCount(NodeType type, int barcodeCount, string paramName = "barcodeCount")
    {
        if (barcodeCount < 0 || barcodeCount > MaxBarcodesPerNode)
            throw new ArgumentOutOfRangeException(
                paramName, barcodeCount, $"条码数量必须在 0..{MaxBarcodesPerNode} 范围内。");

        if (type == NodeType.Project && barcodeCount != 0)
            throw new ArgumentException("Project 为逻辑节点，不允许配置条码数量。", paramName);
    }

    internal static void ValidateNodeId(Guid id, string paramName)
    {
        if (!IsValidNodeId(id))
            throw new ArgumentException(
                $"节点 Id 必须为合法的 RFC 9562 UUID v7（当前值：{id:D}，Version={id.Version}，Variant={id.Variant}）。",
                paramName);
    }

    public static TopologyTree CreateProject(string projectName) => CreateProject(projectName, TopologyProfile.Full);

    public static TopologyTree CreateProject(string projectName, TopologyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var normalizedName = NormalizeName(projectName, nameof(projectName));
        var root = new TopologyNode(Guid.CreateVersion7(), normalizedName, NodeType.Project, parentId: null);

        var nodes = new Dictionary<Guid, TopologyNode> { [root.Id] = root };
        var childrenByParent = new Dictionary<Guid, List<Guid>> { [root.Id] = [] };
        return new TopologyTree(root, profile, nodes, childrenByParent, new Dictionary<Guid, int>());
    }

    public static TopologyTree Restore(
        IEnumerable<TopologyNode> nodes,
        IReadOnlyDictionary<Guid, int> positions) => Restore(nodes, positions, TopologyProfile.Full);

    public static TopologyTree Restore(
        IEnumerable<TopologyNode> nodes,
        IReadOnlyDictionary<Guid, int> positions,
        TopologyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(positions);

        var (root, nodesById, childrenByParent) = BuildGraph(nodes);
        var positionsCopy = new Dictionary<Guid, int>(positions.Count);
        foreach (var pair in positions) positionsCopy.Add(pair.Key, pair.Value);

        TopologyValidator.ValidateStructure(root, profile, nodesById, childrenByParent, positionsCopy);
        return new TopologyTree(root, profile, nodesById, childrenByParent, positionsCopy);
    }

    public TopologyNode GetNode(Guid nodeId) =>
        _nodes.TryGetValue(nodeId, out var node)
            ? node
            : throw new KeyNotFoundException($"未找到指定节点：{nodeId:D}。");

    public bool TryGetNode(Guid nodeId, [NotNullWhen(true)] out TopologyNode? node) =>
        _nodes.TryGetValue(nodeId, out node);

    /// <summary>返回节点所属的柜体，根节点不适用。</summary>
    public TopologyNode GetCabinet(Guid nodeId)
    {
        var node = GetNode(nodeId);
        if (node.Type == NodeType.Project) throw new InvalidOperationException("Project 根节点不属于任何柜体。");
        while (node.ParentId is Guid parentId && parentId != Root.Id) node = _nodes[parentId];
        return node;
    }

    public IReadOnlyList<TopologyNode> GetChildren(Guid parentId)
    {
        if (!_childrenByParent.TryGetValue(parentId, out var childIds))
            throw new KeyNotFoundException($"未找到指定父节点：{parentId:D}。");
        if (childIds.Count == 0) return Array.Empty<TopologyNode>();

        var result = new TopologyNode[childIds.Count];
        for (var i = 0; i < childIds.Count; i++) result[i] = _nodes[childIds[i]];
        return Array.AsReadOnly(result);
    }

    public int GetPosition(Guid nodeId)
    {
        var node = GetNode(nodeId);
        if (node.Type == NodeType.Project)
            throw new InvalidOperationException("Project 为逻辑节点，不具有物理编号。");

        return _positions[nodeId];
    }

    public bool TryGetPosition(Guid nodeId, out int position) =>
        _positions.TryGetValue(nodeId, out position);

    public TopologyNode AddNode(Guid parentId, NodeType type, string name) =>
        AddNode(parentId, type, name, barcodeCount: 0);

    public TopologyNode AddNode(Guid parentId, NodeType type, string name, int barcodeCount)
    {
        var (normalizedName, siblings) = ValidateAddition(parentId, type, name, barcodeCount);
        var position = AllocateSmallestAvailablePosition(siblings);
        var id = CreateUniqueNodeId();
        var node = new TopologyNode(id, normalizedName, type, parentId, barcodeCount);

        _nodes.Add(id, node);
        _childrenByParent.Add(id, []);
        siblings.Add(id);
        _positions.Add(id, position);
        return node;
    }

    public void RenameNode(Guid nodeId, string newName)
    {
        var node = GetNode(nodeId);
        var normalizedName = NormalizeName(newName, nameof(newName));
        if (node.ParentId is Guid parentId) EnsureSiblingNameAvailable(parentId, normalizedName, nodeId);
        node.SetName(normalizedName);
    }

    public void SetBarcodeCount(Guid nodeId, int barcodeCount)
    {
        var node = GetNode(nodeId);
        ValidateBarcodeCount(node.Type, barcodeCount, nameof(barcodeCount));
        node.SetBarcodeCount(barcodeCount);
    }

    /// <summary>按物理编号升序前序遍历子树。</summary>
    public IEnumerable<TopologyNode> EnumerateDepthFirst(Guid startNodeId)
    {
        var start = GetNode(startNodeId);
        return Iterate();

        IEnumerable<TopologyNode> Iterate()
        {
            var stack = new Stack<TopologyNode>();
            stack.Push(start);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                yield return current;

                var children = _childrenByParent[current.Id];
                if (children.Count == 0) continue;
                foreach (var childId in children.OrderByDescending(id => _positions[id]))
                    stack.Push(_nodes[childId]);
            }
        }
    }

    /// <summary>级联删除节点及后代，释放其编号。</summary>
    public IReadOnlyList<TopologyNode> RemoveNode(Guid nodeId)
    {
        var target = GetNode(nodeId);
        if (target.Type == NodeType.Project || target.Id == Root.Id)
            throw new InvalidOperationException("禁止通过普通节点删除操作删除 Project 根节点。");

        var removed = CollectSubtree(nodeId);
        _childrenByParent[target.ParentId!.Value].Remove(nodeId);
        foreach (var node in removed)
        {
            _nodes.Remove(node.Id);
            _childrenByParent.Remove(node.Id);
            _positions.Remove(node.Id);
        }

        return Array.AsReadOnly(removed.ToArray());
    }

    public TopologyTree Clone() => Restore(_nodes.Values, _positions, Profile);

    public void Validate() => TopologyValidator.ValidateStructure(Root, Profile, _nodes, _childrenByParent, _positions);

    private static (TopologyNode Root, Dictionary<Guid, TopologyNode> Nodes, Dictionary<Guid, List<Guid>> Children)
        BuildGraph(IEnumerable<TopologyNode> nodes)
    {
        var nodesById = new Dictionary<Guid, TopologyNode>();
        var childrenByParent = new Dictionary<Guid, List<Guid>>();
        TopologyNode? root = null;

        foreach (var sourceNode in nodes)
        {
            if (sourceNode is null) throw new InvalidOperationException("拓扑节点集合中不允许包含 null 元素。");
            var node = sourceNode.Clone();
            if (!nodesById.TryAdd(node.Id, node))
                throw new InvalidOperationException($"检测到重复的节点 Id：{node.Id:D}。");

            childrenByParent[node.Id] = [];
            if (node.Type != NodeType.Project) continue;
            if (root is not null) throw new InvalidOperationException("项目拓扑禁止存在多个 Project 根节点。");
            root = node;
        }

        if (root is null) throw new InvalidOperationException("项目拓扑缺少唯一的 Project 根节点。");

        foreach (var node in nodesById.Values)
        {
            if (node.Id == root.Id) continue;
            if (node.ParentId is null || !nodesById.ContainsKey(node.ParentId.Value))
                throw new InvalidOperationException(
                    $"节点 {node.Id:D}（{node.Name}）引用了不存在的父节点：{node.ParentId?.ToString("D") ?? "null"}。");
            childrenByParent[node.ParentId.Value].Add(node.Id);
        }

        return (root, nodesById, childrenByParent);
    }

    private (string Name, List<Guid> Siblings) ValidateAddition(
        Guid parentId, NodeType type, string name, int barcodeCount)
    {
        if (!_nodes.TryGetValue(parentId, out var parent))
            throw new KeyNotFoundException($"未找到指定父节点：{parentId:D}。");
        if (!Enum.IsDefined(type))
            throw new ArgumentOutOfRangeException(nameof(type), type, $"非法节点类型：{type}。");
        if (type == NodeType.Project)
            throw new InvalidOperationException("禁止创建第二个 Project 根节点，且 Project 不能作为子节点。");

        if (!Profile.CanHaveChildType(parent.Type, type))
        {
            var allowed = Profile.GetAllowedChildTypes(parent.Type);
            throw new InvalidOperationException(allowed.Count == 0
                ? $"节点类型 {parent.Type} 为最低层级，不允许添加子节点。"
                : $"节点类型 {parent.Type} 仅允许添加 {string.Join(" 或 ", allowed)} 类型的直接子节点，不允许添加 {type}。");
        }

        var normalizedName = NormalizeName(name, nameof(name));
        ValidateBarcodeCount(type, barcodeCount, nameof(barcodeCount));
        var siblings = _childrenByParent[parentId];
        if (siblings.Count > 0) EnsureSameKind(parent, _nodes[siblings[0]].Type, type);
        if (siblings.Count >= MaxChildrenPerNode)
            throw new InvalidOperationException($"父节点 {parentId:D} 下的直接子节点数量已达到上限 {MaxChildrenPerNode}。");

        EnsureSiblingNameAvailable(parentId, normalizedName, exceptNodeId: null);
        return (normalizedName, siblings);
    }

    // 混放后无法按数量增减，也分不清治具层数。
    internal static void EnsureSameKind(TopologyNode parent, NodeType existing, NodeType added)
    {
        if (existing != added)
            throw new InvalidOperationException(
                $"“{parent.Name}”下面只能放同一种节点，已有{NodeTypes.LabelOf(existing)}，不能再放{NodeTypes.LabelOf(added)}。");
    }

    private void EnsureSiblingNameAvailable(Guid parentId, string normalizedName, Guid? exceptNodeId)
    {
        foreach (var siblingId in _childrenByParent[parentId])
        {
            if (siblingId != exceptNodeId && NameComparer.Equals(_nodes[siblingId].Name, normalizedName))
                throw new InvalidOperationException($"父节点 {parentId:D} 下已存在同名子节点 \"{normalizedName}\"。");
        }
    }

    private List<TopologyNode> CollectSubtree(Guid nodeId)
    {
        var collected = new List<TopologyNode>();
        var queue = new Queue<Guid>();
        queue.Enqueue(nodeId);
        while (queue.Count > 0)
        {
            var currentId = queue.Dequeue();
            collected.Add(_nodes[currentId]);
            foreach (var childId in _childrenByParent[currentId]) queue.Enqueue(childId);
        }

        return collected;
    }

    private int AllocateSmallestAvailablePosition(List<Guid> siblings)
    {
        Span<bool> used = stackalloc bool[MaxPosition + 1];
        foreach (var siblingId in siblings) used[_positions[siblingId]] = true;
        for (var candidate = MinPosition; candidate <= MaxPosition; candidate++)
        {
            if (!used[candidate]) return candidate;
        }

        throw new InvalidOperationException($"无法分配可用物理编号（范围 {MinPosition}..{MaxPosition} 已耗尽）。");
    }

    private Guid CreateUniqueNodeId()
    {
        Guid id;
        do { id = Guid.CreateVersion7(); } while (!IsValidNodeId(id) || _nodes.ContainsKey(id));
        return id;
    }
}
