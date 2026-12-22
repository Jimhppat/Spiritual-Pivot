using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace SpiritualPivot.Kernel.Topology;

/// <summary>
/// 单根多叉物理拓扑树，统一维护项目层级约束、子节点上限、命名唯一性、级联删除与物理编号分配规则。
/// </summary>
public sealed class TopologyTree
{
    /// <summary>
    /// 单个父节点允许拥有的直接子节点数量硬性上限。
    /// </summary>
    public const int MaxChildrenPerNode = 128;

    /// <summary>
    /// 物理编号最小合法值（对应 1..128 范围）。
    /// </summary>
    public const int MinPosition = 1;

    /// <summary>
    /// 物理编号最大合法值，与单父节点最大子节点上限保持一致。
    /// </summary>
    public const int MaxPosition = MaxChildrenPerNode;

    /// <summary>
    /// 单个节点允许配置的 SN 条码数量上限（范围 0..64）。
    /// </summary>
    public const int MaxBarcodesPerNode = 64;

    /// <summary>
    /// 节点名称比较规则：采用区分大小写的 Ordinal 比较，与 SQLite 默认 BINARY 排序规则一致。
    /// </summary>
    public static readonly StringComparison NameComparison = StringComparison.Ordinal;

    /// <summary>
    /// 与 <see cref="NameComparison"/> 对应的字符串比较器。
    /// </summary>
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

    /// <summary>
    /// 所有物理节点（不含 Project 根节点）的 UUID 到物理编号映射。
    /// </summary>
    public IReadOnlyDictionary<Guid, int> Positions => _readOnlyPositions;

    /// <summary>
    /// 兼容完整层级的调用方。项目内的父子规则由当前树的 Profile 提供。
    /// </summary>
    public static NodeType? GetAllowedChildType(NodeType parentType) =>
        TopologyProfile.Full.GetAllowedChildType(parentType);

    /// <summary>
    /// 判断完整层级下父节点是否允许挂载指定类型的直接子节点。
    /// </summary>
    public static bool CanHaveChildType(NodeType parentType, NodeType childType) =>
        TopologyProfile.Full.CanHaveChildType(parentType, childType);

    /// <summary>
    /// 校验并规范化节点名称（必填、非纯空白、去除首尾空白）。
    /// </summary>
    public static string NormalizeName(string? name, string paramName = "name")
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("节点名称不能为空或纯空白。", paramName);
        }

        return name.Trim();
    }

    /// <summary>
    /// 判断节点身份标识是否符合 RFC 9562 UUID v7 规范（非空、Version=7 且 Variant 为 10xx 即 8..11）。
    /// </summary>
    public static bool IsValidNodeId(Guid id) =>
        id != Guid.Empty &&
        id.Version == 7 &&
        id.Variant is >= 8 and <= 11;

    /// <summary>
    /// 校验条码数量：范围 0..<see cref="MaxBarcodesPerNode"/>，Project 逻辑节点必须为 0。
    /// </summary>
    public static void ValidateBarcodeCount(NodeType type, int barcodeCount, string paramName = "barcodeCount")
    {
        if (barcodeCount < 0 || barcodeCount > MaxBarcodesPerNode)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                barcodeCount,
                $"条码数量必须在 0..{MaxBarcodesPerNode} 范围内。");
        }

        if (type == NodeType.Project && barcodeCount != 0)
        {
            throw new ArgumentException("Project 为逻辑节点，不允许配置条码数量。", paramName);
        }
    }

    internal static void ValidateNodeId(Guid id, string paramName)
    {
        if (!IsValidNodeId(id))
        {
            throw new ArgumentException(
                $"节点 Id 必须为合法的 RFC 9562 UUID v7（当前值：{id:D}，Version={id.Version}，Variant={id.Variant}）。",
                paramName);
        }
    }

    /// <summary>
    /// 创建仅包含单个 Project 根节点的新项目拓扑树。
    /// </summary>
    public static TopologyTree CreateProject(string projectName) => CreateProject(projectName, TopologyProfile.Full);

    public static TopologyTree CreateProject(string projectName, TopologyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var normalizedName = NormalizeName(projectName, nameof(projectName));
        var root = new TopologyNode(Guid.CreateVersion7(), normalizedName, NodeType.Project, parentId: null);

        var nodes = new Dictionary<Guid, TopologyNode> { [root.Id] = root };
        var childrenByParent = new Dictionary<Guid, List<Guid>> { [root.Id] = [] };
        var positions = new Dictionary<Guid, int>();

        return new TopologyTree(root, profile, nodes, childrenByParent, positions);
    }

    /// <summary>
    /// 从持久化节点集合与物理编号映射恢复拓扑树，并执行全量合法性校验。
    /// </summary>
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

        var nodesById = new Dictionary<Guid, TopologyNode>();
        var childrenByParent = new Dictionary<Guid, List<Guid>>();
        TopologyNode? root = null;

        foreach (var sourceNode in nodes)
        {
            if (sourceNode is null)
            {
                throw new InvalidOperationException("拓扑节点集合中不允许包含 null 元素。");
            }

            // 防御性克隆，避免外部或其它拓扑树共享可变节点实例。
            var node = sourceNode.Clone();
            if (!nodesById.TryAdd(node.Id, node))
            {
                throw new InvalidOperationException($"检测到重复的节点 Id：{node.Id:D}。");
            }

            childrenByParent[node.Id] = [];

            if (node.Type == NodeType.Project)
            {
                if (root is not null)
                {
                    throw new InvalidOperationException("项目拓扑禁止存在多个 Project 根节点。");
                }

                root = node;
            }
        }

        if (root is null)
        {
            throw new InvalidOperationException("项目拓扑缺少唯一的 Project 根节点。");
        }

        foreach (var node in nodesById.Values)
        {
            if (node.Id == root.Id)
            {
                continue;
            }

            if (node.ParentId is null || !nodesById.ContainsKey(node.ParentId.Value))
            {
                throw new InvalidOperationException(
                    $"节点 {node.Id:D}（{node.Name}）引用了不存在的父节点：{node.ParentId?.ToString("D") ?? "null"}。");
            }

            childrenByParent[node.ParentId.Value].Add(node.Id);
        }

        var positionsCopy = new Dictionary<Guid, int>(positions.Count);
        foreach (var pair in positions)
        {
            positionsCopy.Add(pair.Key, pair.Value);
        }

        ValidateStructure(root, profile, nodesById, childrenByParent, positionsCopy);
        return new TopologyTree(root, profile, nodesById, childrenByParent, positionsCopy);
    }

    public TopologyNode GetNode(Guid nodeId)
    {
        if (!_nodes.TryGetValue(nodeId, out var node))
        {
            throw new KeyNotFoundException($"未找到指定节点：{nodeId:D}。");
        }

        return node;
    }

    public bool TryGetNode(Guid nodeId, [NotNullWhen(true)] out TopologyNode? node) =>
        _nodes.TryGetValue(nodeId, out node);

    public IReadOnlyList<TopologyNode> GetChildren(Guid parentId)
    {
        if (!_childrenByParent.TryGetValue(parentId, out var childIds))
        {
            throw new KeyNotFoundException($"未找到指定父节点：{parentId:D}。");
        }

        if (childIds.Count == 0)
        {
            return Array.Empty<TopologyNode>();
        }

        var result = new TopologyNode[childIds.Count];
        for (var i = 0; i < childIds.Count; i++)
        {
            result[i] = _nodes[childIds[i]];
        }

        return Array.AsReadOnly(result);
    }

    public int GetPosition(Guid nodeId)
    {
        var node = GetNode(nodeId);
        if (node.Type == NodeType.Project)
        {
            throw new InvalidOperationException("Project 为逻辑节点，不具有物理编号。");
        }

        return _positions[nodeId];
    }

    public bool TryGetPosition(Guid nodeId, out int position) =>
        _positions.TryGetValue(nodeId, out position);

    /// <summary>
    /// 在指定父节点下添加新子节点，并自动分配当前父节点下最小的可用物理编号（1..128）。
    /// </summary>
    public TopologyNode AddNode(Guid parentId, NodeType type, string name) =>
        AddNode(parentId, type, name, barcodeCount: 0);

    /// <summary>
    /// 在指定父节点下添加带有初始条码数量的子节点。
    /// </summary>
    public TopologyNode AddNode(Guid parentId, NodeType type, string name, int barcodeCount)
    {
        if (!_nodes.TryGetValue(parentId, out var parent))
        {
            throw new KeyNotFoundException($"未找到指定父节点：{parentId:D}。");
        }

        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, $"非法节点类型：{type}。");
        }

        if (type == NodeType.Project)
        {
            throw new InvalidOperationException("禁止创建第二个 Project 根节点，且 Project 不能作为子节点。");
        }

        var allowedChildType = Profile.GetAllowedChildType(parent.Type);
        if (allowedChildType is null)
        {
            throw new InvalidOperationException($"节点类型 {parent.Type} 为最低层级，不允许添加子节点。");
        }

        if (allowedChildType != type)
        {
            throw new InvalidOperationException(
                $"节点类型 {parent.Type} 仅允许添加 {allowedChildType} 类型的直接子节点，不允许添加 {type}。");
        }

        var normalizedName = NormalizeName(name, nameof(name));
        ValidateBarcodeCount(type, barcodeCount, nameof(barcodeCount));
        var siblings = _childrenByParent[parentId];

        if (siblings.Count >= MaxChildrenPerNode)
        {
            throw new InvalidOperationException(
                $"父节点 {parentId:D} 下的直接子节点数量已达到上限 {MaxChildrenPerNode}。");
        }

        foreach (var siblingId in siblings)
        {
            if (NameComparer.Equals(_nodes[siblingId].Name, normalizedName))
            {
                throw new InvalidOperationException(
                    $"父节点 {parentId:D} 下已存在同名子节点 \"{normalizedName}\"。");
            }
        }

        var position = AllocateSmallestAvailablePosition(siblings);
        var id = CreateUniqueNodeId();
        var node = new TopologyNode(id, normalizedName, type, parentId, barcodeCount);

        _nodes.Add(id, node);
        _childrenByParent.Add(id, []);
        siblings.Add(id);
        _positions.Add(id, position);

        return node;
    }

    /// <summary>
    /// 修改节点名称，保持节点 UUID 与物理编号不变，并校验同父级兄弟节点不可重名。
    /// </summary>
    public void RenameNode(Guid nodeId, string newName)
    {
        var node = GetNode(nodeId);
        var normalizedName = NormalizeName(newName, nameof(newName));

        if (node.ParentId is Guid parentId)
        {
            foreach (var siblingId in _childrenByParent[parentId])
            {
                if (siblingId != nodeId && NameComparer.Equals(_nodes[siblingId].Name, normalizedName))
                {
                    throw new InvalidOperationException(
                        $"父节点 {parentId:D} 下已存在同名子节点 \"{normalizedName}\"。");
                }
            }
        }

        node.SetName(normalizedName);
    }

    /// <summary>
    /// 设置节点需要扫描的条码数量（0..<see cref="MaxBarcodesPerNode"/>），Project 根节点不允许设置。
    /// </summary>
    public void SetBarcodeCount(Guid nodeId, int barcodeCount)
    {
        var node = GetNode(nodeId);
        ValidateBarcodeCount(node.Type, barcodeCount, nameof(barcodeCount));
        node.SetBarcodeCount(barcodeCount);
    }

    /// <summary>
    /// 从指定节点开始按前序深度优先顺序枚举其子树（含起点），同一父节点下的子节点按物理编号升序访问。
    /// </summary>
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
                // 按物理编号降序压栈，出栈即为升序。
                foreach (var childId in children.OrderByDescending(id => _positions[id]))
                {
                    stack.Push(_nodes[childId]);
                }
            }
        }
    }

    /// <summary>
    /// 级联删除目标节点及其全部后代节点，并释放对应物理编号，不重排其他兄弟节点编号。
    /// </summary>
    public IReadOnlyList<TopologyNode> RemoveNode(Guid nodeId)
    {
        var target = GetNode(nodeId);
        if (target.Type == NodeType.Project || target.Id == Root.Id)
        {
            throw new InvalidOperationException("禁止通过普通节点删除操作删除 Project 根节点。");
        }

        var removed = new List<TopologyNode>();
        var queue = new Queue<Guid>();
        queue.Enqueue(nodeId);

        while (queue.Count > 0)
        {
            var currentId = queue.Dequeue();
            removed.Add(_nodes[currentId]);

            foreach (var childId in _childrenByParent[currentId])
            {
                queue.Enqueue(childId);
            }
        }

        _childrenByParent[target.ParentId!.Value].Remove(nodeId);

        foreach (var node in removed)
        {
            _nodes.Remove(node.Id);
            _childrenByParent.Remove(node.Id);
            _positions.Remove(node.Id);
        }

        return Array.AsReadOnly(removed.ToArray());
    }

    /// <summary>
    /// 创建当前拓扑树的深拷贝副本。
    /// </summary>
    public TopologyTree Clone() => Restore(_nodes.Values, _positions, Profile);

    /// <summary>
    /// 对当前拓扑树执行完整的层级、数量、命名及物理编号合法性校验。
    /// </summary>
    public void Validate() => ValidateStructure(Root, Profile, _nodes, _childrenByParent, _positions);

    private int AllocateSmallestAvailablePosition(List<Guid> siblings)
    {
        Span<bool> used = stackalloc bool[MaxPosition + 1];

        foreach (var siblingId in siblings)
        {
            var position = _positions[siblingId];
            used[position] = true;
        }

        for (var candidate = MinPosition; candidate <= MaxPosition; candidate++)
        {
            if (!used[candidate])
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"无法分配可用物理编号（范围 {MinPosition}..{MaxPosition} 已耗尽）。");
    }

    private Guid CreateUniqueNodeId()
    {
        Guid id;
        do
        {
            id = Guid.CreateVersion7();
        }
        while (!IsValidNodeId(id) || _nodes.ContainsKey(id));

        return id;
    }

    private static void ValidateStructure(
        TopologyNode root,
        TopologyProfile profile,
        Dictionary<Guid, TopologyNode> nodesById,
        Dictionary<Guid, List<Guid>> childrenByParent,
        Dictionary<Guid, int> positions)
    {
        if (!IsValidNodeId(root.Id) || root.Type != NodeType.Project || root.ParentId is not null)
        {
            throw new InvalidOperationException("根节点必须为合法的 UUID v7 Project 节点且 ParentId 为 null。");
        }

        if (!nodesById.TryGetValue(root.Id, out var storedRoot) || !ReferenceEquals(storedRoot, root))
        {
            throw new InvalidOperationException("根节点未包含在拓扑节点集合中。");
        }

        if (positions.ContainsKey(root.Id))
        {
            throw new InvalidOperationException("Project 根节点为逻辑节点，不允许配置物理编号。");
        }

        foreach (var nodeId in positions.Keys)
        {
            if (!nodesById.ContainsKey(nodeId))
            {
                throw new InvalidOperationException($"物理编号映射包含不存在的节点 Id：{nodeId:D}。");
            }
        }

        var expectedPhysicalNodeCount = nodesById.Count - 1;
        if (positions.Count != expectedPhysicalNodeCount)
        {
            throw new InvalidOperationException(
                $"物理编号数量与物理节点数量不匹配：期望 {expectedPhysicalNodeCount}，实际 {positions.Count}。");
        }

        var rootCount = 0;
        foreach (var node in nodesById.Values)
        {
            if (!IsValidNodeId(node.Id))
            {
                throw new InvalidOperationException($"节点 {node.Id:D} 不符合 RFC 9562 UUID v7 约束。");
            }

            if (!Enum.IsDefined(node.Type))
            {
                throw new InvalidOperationException($"节点 {node.Id:D} 包含非法类型：{node.Type}。");
            }

            if (string.IsNullOrWhiteSpace(node.Name) || !NameComparer.Equals(node.Name, node.Name.Trim()))
            {
                throw new InvalidOperationException($"节点 {node.Id:D} 名称非法或包含未清理的首尾空白。");
            }

            if (node.BarcodeCount < 0 || node.BarcodeCount > MaxBarcodesPerNode ||
                (node.Type == NodeType.Project && node.BarcodeCount != 0))
            {
                throw new InvalidOperationException($"节点 {node.Id:D} 的条码数量 {node.BarcodeCount} 非法。");
            }

            if (node.Type == NodeType.Project || node.ParentId is null)
            {
                if (node.Type != NodeType.Project || node.ParentId is not null)
                {
                    throw new InvalidOperationException($"节点 {node.Id:D} 的根节点属性不一致。");
                }

                rootCount++;
                continue;
            }

            if (node.ParentId.Value == node.Id)
            {
                throw new InvalidOperationException($"节点 {node.Id:D} 不允许将自身作为父节点。");
            }

            if (!nodesById.TryGetValue(node.ParentId.Value, out var parent))
            {
                throw new InvalidOperationException($"节点 {node.Id:D} 缺少有效父节点 {node.ParentId.Value:D}。");
            }

            if (!profile.CanHaveChildType(parent.Type, node.Type))
            {
                throw new InvalidOperationException(
                    $"非法父子节点关系：{parent.Type}（{parent.Id:D}）不允许包含 {node.Type}（{node.Id:D}）。");
            }
        }

        if (rootCount != 1)
        {
            throw new InvalidOperationException($"项目拓扑必须且只能包含一个 Project 根节点，当前数量：{rootCount}。");
        }

        // 从根节点遍历整棵树，同时校验可达性（杜绝循环引用与孤立子图）、同父级数量、重名与物理编号唯一性。
        var visited = new HashSet<Guid>(nodesById.Count);
        var queue = new Queue<Guid>();
        var siblingNames = new HashSet<string>(NameComparer);
        visited.Add(root.Id);
        queue.Enqueue(root.Id);
        Span<bool> usedPositions = stackalloc bool[MaxPosition + 1];

        while (queue.Count > 0)
        {
            var currentId = queue.Dequeue();
            var childIds = childrenByParent[currentId];

            if (childIds.Count > MaxChildrenPerNode)
            {
                throw new InvalidOperationException(
                    $"父节点 {currentId:D} 的直接子节点数量为 {childIds.Count}，超过上限 {MaxChildrenPerNode}。");
            }

            siblingNames.Clear();
            usedPositions.Clear();

            foreach (var childId in childIds)
            {
                if (!visited.Add(childId))
                {
                    throw new InvalidOperationException($"拓扑树存在循环引用或重复挂载节点：{childId:D}。");
                }

                var child = nodesById[childId];
                if (!siblingNames.Add(child.Name))
                {
                    throw new InvalidOperationException(
                        $"父节点 {currentId:D} 下存在重名子节点 \"{child.Name}\"。");
                }

                if (!positions.TryGetValue(childId, out var position))
                {
                    throw new InvalidOperationException($"物理节点 {childId:D}（{child.Name}）缺失物理编号。");
                }

                if (position < MinPosition || position > MaxPosition)
                {
                    throw new InvalidOperationException(
                        $"物理节点 {childId:D} 的物理编号 {position} 超出合法范围 {MinPosition}..{MaxPosition}。");
                }

                if (usedPositions[position])
                {
                    throw new InvalidOperationException(
                        $"父节点 {currentId:D} 下存在重复的物理编号：{position}。");
                }

                usedPositions[position] = true;
                queue.Enqueue(childId);
            }
        }

        if (visited.Count != nodesById.Count)
        {
            throw new InvalidOperationException(
                $"检测到孤立节点或循环引用：节点总数 {nodesById.Count}，自根节点可达 {visited.Count}。");
        }
    }
}
