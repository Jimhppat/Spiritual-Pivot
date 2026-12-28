using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Kernel.Scanning;

/// <summary>纯内存扫描会话，游标由首个空槽位推导。</summary>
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
            throw new InvalidOperationException("扫描范围内没有配置条码数量的节点。");

        if (controlGroupId is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(controlGroupName);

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
                throw new InvalidOperationException($"扫描会话包含重复的节点：{node.NodeId:D}。");
        }
    }

    public Guid SessionId { get; }
    public Guid ProjectId { get; }
    public Guid ScopeNodeId { get; }
    public DateTimeOffset CreatedAt { get; }
    public Guid? ControlGroupId { get; }
    public string? ControlGroupName { get; }
    public IReadOnlyList<NodeScanContext> Nodes => _nodes;
    public int ExpectedTotal => _nodes.Sum(static node => node.ExpectedCount);
    public int ScannedTotal => _slotByBarcode.Count;
    public bool IsComplete => Cursor is null;
    public Guid? FocusNodeId => _focusNodeId;

    /// <summary>下一次扫描的目标槽位。</summary>
    public ScanSlot? Cursor
    {
        get
        {
            if (_focusNodeId is Guid focusId && _nodesById[focusId].FirstEmptySlot is int focusSlot)
                return new ScanSlot(focusId, focusSlot);

            foreach (var node in _nodes)
            {
                if (node.FirstEmptySlot is int slot) return new ScanSlot(node.NodeId, slot);
            }

            return null;
        }
    }

    /// <summary>按前序 DFS 从指定节点创建会话。</summary>
    public static ScanSession Create(TopologyTree tree, Guid scopeNodeId)
    {
        ArgumentNullException.ThrowIfNull(tree);

        var nodes = new List<NodeScanContext>();
        AppendDepthFirst(tree, scopeNodeId, nodes);
        return new ScanSession(
            Guid.CreateVersion7(), tree.Root.Id, scopeNodeId, DateTimeOffset.UtcNow,
            nodes.ToArray(), controlGroupId: null, controlGroupName: null);
    }

    /// <summary>按控制组子树物理顺序创建会话。</summary>
    public static ScanSession CreateForControlGroup(TopologyTree tree, NodeGroup group)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(group);
        NodeGroup.Validate(tree, NodeGroupKind.Control, [group.WithParent(null)]);

        var roots = group.GetRootIds(tree);
        if (roots.Count == 0)
            throw new InvalidOperationException($"控制组 {group.Name} 还没有加入节点。");

        var nodes = new List<NodeScanContext>();
        foreach (var rootId in roots) AppendDepthFirst(tree, rootId, nodes);

        return new ScanSession(
            Guid.CreateVersion7(), tree.Root.Id, roots[0], DateTimeOffset.UtcNow,
            nodes.ToArray(), group.Id, group.Name);
    }

    /// <summary>从持久化数据恢复并校验会话。</summary>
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
                throw new InvalidOperationException($"扫描节点的 DFS 序号不连续：期望 {i}，实际 {ordered[i].DfsOrder}。");
        }

        var session = new ScanSession(
            sessionId, projectId, scopeNodeId, createdAt, ordered, controlGroupId, controlGroupName);
        foreach (var (nodeId, slotIndex, value) in barcodes)
            session.Fill(new ScanSlot(nodeId, slotIndex), value);

        return session;
    }

    public NodeScanContext GetNode(Guid nodeId) =>
        _nodesById.TryGetValue(nodeId, out var node)
            ? node
            : throw new KeyNotFoundException($"扫描会话中不存在节点：{nodeId:D}。");

    /// <summary>判断两会话节点顺序与条码数是否一致。</summary>
    public bool HasSameScanOrder(ScanSession other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return _nodes.Length == other._nodes.Length &&
               _nodes.Zip(other._nodes).All(static pair =>
                   pair.First.NodeId == pair.Second.NodeId &&
                   pair.First.ExpectedCount == pair.Second.ExpectedCount);
    }

    public void Focus(Guid? nodeId)
    {
        if (nodeId is Guid id) GetNode(id);
        _focusNodeId = nodeId;
    }

    /// <summary>校验条码并确定槽位，不修改状态。</summary>
    public (ScanSlot Slot, string Value) PlanScan(string? rawValue)
    {
        var value = NormalizeBarcode(rawValue);
        EnsureUnique(value);
        var cursor = Cursor ?? throw new InvalidOperationException("本次扫描会话的所有条码都已扫描完成。");
        return (cursor, value);
    }

    public void Fill(ScanSlot slot, string value)
    {
        var node = GetNode(slot.NodeId);
        var normalized = NormalizeBarcode(value);
        if (!string.Equals(normalized, value, StringComparison.Ordinal))
            throw new ArgumentException("条码必须先经过规范化（去除首尾空白）。", nameof(value));

        EnsureUnique(value);
        node.Set(slot.SlotIndex, value);
        _slotByBarcode.Add(value, slot);
    }

    public void ClearNode(Guid nodeId)
    {
        var node = GetNode(nodeId);
        foreach (var value in node.Clear()) _slotByBarcode.Remove(value);
        _focusNodeId = nodeId;
    }

    public static string NormalizeBarcode(string? rawValue)
    {
        var value = rawValue?.Trim();
        if (string.IsNullOrEmpty(value)) throw new ArgumentException("条码不能为空。");
        return value;
    }

    private void EnsureUnique(string value)
    {
        if (_slotByBarcode.TryGetValue(value, out var existing))
            throw new InvalidOperationException(
                $"条码 {value} 已扫描在 {GetNode(existing.NodeId).Path} 的第 {existing.SlotIndex} 个槽位。");
    }

    private static void AppendDepthFirst(TopologyTree tree, Guid startNodeId, List<NodeScanContext> nodes)
    {
        foreach (var node in tree.EnumerateDepthFirst(startNodeId))
        {
            if (node.BarcodeCount == 0) continue;
            nodes.Add(new NodeScanContext(
                node.Id, node.ParentId, node.Type, node.Name,
                BuildPath(tree, node), tree.GetPosition(node.Id), node.BarcodeCount, nodes.Count));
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
