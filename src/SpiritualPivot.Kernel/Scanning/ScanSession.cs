using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Kernel.Scanning;

/// <summary>
/// 一次扫描作业：按前序深度优先顺序排列的节点上下文集合，纯内存状态，不涉及 IO。
/// 下一个扫描位置（<see cref="Cursor"/>）不存储，始终由“第一个空槽位”推导，因此清空节点或重新打开会话后可直接续扫。
/// </summary>
public sealed class ScanSession
{
    private readonly NodeScanContext[] _nodes;
    private readonly Dictionary<Guid, NodeScanContext> _nodesById;
    private readonly Dictionary<string, ScanSlot> _slotByBarcode = new(StringComparer.Ordinal);
    private Guid? _focusNodeId;

    private ScanSession(
        Guid sessionId,
        Guid projectId,
        Guid scopeNodeId,
        DateTimeOffset createdAt,
        NodeScanContext[] nodes,
        Guid? controlGroupId,
        string? controlGroupName)
    {
        if (nodes.Length == 0)
        {
            throw new InvalidOperationException("扫描范围内没有配置条码数量的节点。");
        }

        if (controlGroupId is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(controlGroupName);
        }

        SessionId = sessionId;
        ProjectId = projectId;
        ScopeNodeId = scopeNodeId;
        CreatedAt = createdAt;
        ControlGroupId = controlGroupId;
        ControlGroupName = controlGroupId is null ? null : controlGroupName;
        _nodes = nodes;
        _nodesById = new Dictionary<Guid, NodeScanContext>(nodes.Length);

        foreach (var node in nodes)
        {
            if (!_nodesById.TryAdd(node.NodeId, node))
            {
                throw new InvalidOperationException($"扫描会话包含重复的节点：{node.NodeId:D}。");
            }
        }
    }

    public Guid SessionId { get; }

    public Guid ProjectId { get; }

    /// <summary>
    /// 扫描范围的起点节点（DFS 起点）；控制组会话为第一棵子树的根节点。
    /// </summary>
    public Guid ScopeNodeId { get; }

    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// 控制组会话所属的控制组；按节点范围创建的会话为 null。
    /// </summary>
    public Guid? ControlGroupId { get; }

    /// <summary>
    /// 创建会话时的控制组名称，与节点配置一起冻结。
    /// </summary>
    public string? ControlGroupName { get; }

    /// <summary>
    /// 按 DFS 扫描顺序排列的节点上下文。
    /// </summary>
    public IReadOnlyList<NodeScanContext> Nodes => _nodes;

    public int ExpectedTotal => _nodes.Sum(static node => node.ExpectedCount);

    public int ScannedTotal => _slotByBarcode.Count;

    public bool IsComplete => Cursor is null;

    /// <summary>
    /// 手动选中的节点；为 null 时按 DFS 顺序推进。
    /// </summary>
    public Guid? FocusNodeId => _focusNodeId;

    /// <summary>
    /// 下一次扫描写入的位置：优先为选中节点的第一个空槽位；选中节点已扫满或未选中时，为 DFS 顺序中的第一个空槽位；全部扫完时为 null。
    /// </summary>
    public ScanSlot? Cursor
    {
        get
        {
            if (_focusNodeId is Guid focusId && _nodesById[focusId].FirstEmptySlot is int focusSlot)
            {
                return new ScanSlot(focusId, focusSlot);
            }

            foreach (var node in _nodes)
            {
                if (node.FirstEmptySlot is int slot)
                {
                    return new ScanSlot(node.NodeId, slot);
                }
            }

            return null;
        }
    }

    /// <summary>
    /// 从拓扑树创建新会话：从 <paramref name="scopeNodeId"/> 开始前序 DFS，只为条码数量大于 0 的节点生成上下文，并冻结当时的配置。
    /// </summary>
    public static ScanSession Create(TopologyTree tree, Guid scopeNodeId)
    {
        ArgumentNullException.ThrowIfNull(tree);

        var nodes = new List<NodeScanContext>();
        AppendDepthFirst(tree, scopeNodeId, nodes);
        return new ScanSession(
            Guid.CreateVersion7(),
            tree.Root.Id,
            scopeNodeId,
            DateTimeOffset.UtcNow,
            nodes.ToArray(),
            controlGroupId: null,
            controlGroupName: null);
    }

    /// <summary>
    /// 为控制组创建新会话：起点是组内每棵子树的根节点，多个起点按物理顺序依次做前序 DFS，扫描顺序在创建时冻结。
    /// </summary>
    public static ScanSession CreateForControlGroup(TopologyTree tree, ControlGroup group)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(group);
        ControlGroup.Validate(tree, [group]);

        var roots = group.GetRootIds(tree);
        if (roots.Count == 0)
        {
            throw new InvalidOperationException($"控制组 {group.Name} 还没有加入节点。");
        }

        var nodes = new List<NodeScanContext>();
        foreach (var rootId in roots)
        {
            AppendDepthFirst(tree, rootId, nodes);
        }

        return new ScanSession(
            Guid.CreateVersion7(),
            tree.Root.Id,
            roots[0],
            DateTimeOffset.UtcNow,
            nodes.ToArray(),
            group.Id,
            group.Name);
    }

    /// <summary>
    /// 从持久化数据恢复会话，按 <see cref="NodeScanContext.DfsOrder"/> 排序并重新校验槽位范围与条码唯一性。
    /// </summary>
    public static ScanSession Restore(
        Guid sessionId,
        Guid projectId,
        Guid scopeNodeId,
        DateTimeOffset createdAt,
        IEnumerable<NodeScanContext> nodes,
        IEnumerable<(Guid NodeId, int SlotIndex, string Value)> barcodes,
        Guid? controlGroupId = null,
        string? controlGroupName = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(barcodes);

        var ordered = nodes.OrderBy(static node => node.DfsOrder).ToArray();
        for (var i = 0; i < ordered.Length; i++)
        {
            if (ordered[i].DfsOrder != i)
            {
                throw new InvalidOperationException($"扫描节点的 DFS 序号不连续：期望 {i}，实际 {ordered[i].DfsOrder}。");
            }
        }

        var session = new ScanSession(
            sessionId, projectId, scopeNodeId, createdAt, ordered, controlGroupId, controlGroupName);
        foreach (var (nodeId, slotIndex, value) in barcodes)
        {
            session.Fill(new ScanSlot(nodeId, slotIndex), value);
        }

        return session;
    }

    public NodeScanContext GetNode(Guid nodeId) =>
        _nodesById.TryGetValue(nodeId, out var node)
            ? node
            : throw new KeyNotFoundException($"扫描会话中不存在节点：{nodeId:D}。");

    /// <summary>
    /// 两个会话的扫描顺序及各节点条码数量完全一致时返回 true，用于判断旧会话能否按当前配置续扫。
    /// </summary>
    public bool HasSameScanOrder(ScanSession other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return _nodes.Length == other._nodes.Length &&
               _nodes.Zip(other._nodes).All(static pair =>
                   pair.First.NodeId == pair.Second.NodeId &&
                   pair.First.ExpectedCount == pair.Second.ExpectedCount);
    }

    /// <summary>
    /// 选中节点，后续扫描优先写入该节点的空槽位；传入 null 恢复按 DFS 顺序推进。
    /// </summary>
    public void Focus(Guid? nodeId)
    {
        if (nodeId is Guid id)
        {
            GetNode(id);
        }

        _focusNodeId = nodeId;
    }

    /// <summary>
    /// 校验原始扫描输入并确定写入位置，不修改会话状态；调用方持久化成功后再调用 <see cref="Fill"/>。
    /// </summary>
    public (ScanSlot Slot, string Value) PlanScan(string? rawValue)
    {
        var value = NormalizeBarcode(rawValue);
        EnsureUnique(value);

        var cursor = Cursor ?? throw new InvalidOperationException("本次扫描会话的所有条码都已扫描完成。");
        return (cursor, value);
    }

    /// <summary>
    /// 将条码写入指定槽位：槽位必须为空，条码在会话内必须唯一。
    /// </summary>
    public void Fill(ScanSlot slot, string value)
    {
        var node = GetNode(slot.NodeId);
        var normalized = NormalizeBarcode(value);
        if (!string.Equals(normalized, value, StringComparison.Ordinal))
        {
            throw new ArgumentException("条码必须先经过规范化（去除首尾空白）。", nameof(value));
        }

        EnsureUnique(value);
        node.Set(slot.SlotIndex, value);
        _slotByBarcode.Add(value, slot);
    }

    /// <summary>
    /// 清空单个节点的全部条码以便重扫，并选中该节点；其他节点不受影响。
    /// </summary>
    public void ClearNode(Guid nodeId)
    {
        var node = GetNode(nodeId);
        foreach (var value in node.Clear())
        {
            _slotByBarcode.Remove(value);
        }

        _focusNodeId = nodeId;
    }

    public static string NormalizeBarcode(string? rawValue)
    {
        var value = rawValue?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            throw new ArgumentException("条码不能为空。");
        }

        return value;
    }

    private void EnsureUnique(string value)
    {
        if (_slotByBarcode.TryGetValue(value, out var existing))
        {
            throw new InvalidOperationException(
                $"条码 {value} 已扫描在 {GetNode(existing.NodeId).Path} 的第 {existing.SlotIndex} 个槽位。");
        }
    }

    // 从起点开始前序 DFS，只为条码数量大于 0 的节点生成上下文；DfsOrder 接续已有节点，多个起点共用一个顺序。
    private static void AppendDepthFirst(TopologyTree tree, Guid startNodeId, List<NodeScanContext> nodes)
    {
        foreach (var node in tree.EnumerateDepthFirst(startNodeId))
        {
            if (node.BarcodeCount == 0)
            {
                continue;
            }

            nodes.Add(new NodeScanContext(
                node.Id,
                node.ParentId,
                node.Type,
                node.Name,
                BuildPath(tree, node),
                tree.GetPosition(node.Id),
                node.BarcodeCount,
                nodes.Count));
        }
    }

    private static string BuildPath(TopologyTree tree, TopologyNode node)
    {
        var names = new Stack<string>();
        for (TopologyNode? current = node; current is { Type: not NodeType.Project }; current =
                 current.ParentId is Guid parentId ? tree.GetNode(parentId) : null)
        {
            names.Push(current.Name);
        }

        return string.Join(" / ", names);
    }
}
