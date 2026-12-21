using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Kernel.Scanning;

/// <summary>
/// 节点扫描状态，由已填槽位数派生，不单独存储。
/// </summary>
public enum NodeScanStatus
{
    Empty,
    Partial,
    Complete
}

/// <summary>
/// 扫描槽位：节点内槽位序号从 1 开始。
/// </summary>
public readonly record struct ScanSlot(Guid NodeId, int SlotIndex);

/// <summary>
/// 单个节点在一次扫描会话中的独立上下文（节点快照）：创建会话时冻结的拓扑配置 + 本节点的条码槽位。
/// 槽位只能经由 <see cref="ScanSession"/> 修改，以保证会话内条码唯一性。
/// </summary>
public sealed class NodeScanContext
{
    private readonly string?[] _barcodes;

    public NodeScanContext(
        Guid nodeId,
        Guid? parentId,
        NodeType type,
        string name,
        string path,
        int position,
        int expectedCount,
        int dfsOrder)
    {
        if (type == NodeType.Project || !Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "扫描节点类型必须为五类物理节点之一。");
        }

        if (expectedCount < 1 || expectedCount > TopologyTree.MaxBarcodesPerNode)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expectedCount),
                expectedCount,
                $"扫描节点的条码数量必须在 1..{TopologyTree.MaxBarcodesPerNode} 范围内。");
        }

        if (position < TopologyTree.MinPosition || position > TopologyTree.MaxPosition)
        {
            throw new ArgumentOutOfRangeException(nameof(position), position, "物理编号超出合法范围。");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        NodeId = nodeId;
        ParentId = parentId;
        Type = type;
        Name = name;
        Path = path;
        Position = position;
        ExpectedCount = expectedCount;
        DfsOrder = dfsOrder;
        _barcodes = new string?[expectedCount];
    }

    public Guid NodeId { get; }

    public Guid? ParentId { get; }

    public NodeType Type { get; }

    public string Name { get; }

    /// <summary>
    /// 自 Project 下一级开始的节点名称路径，如“柜体01 / 层01 / 槽位01”。
    /// </summary>
    public string Path { get; }

    public int Position { get; }

    public int ExpectedCount { get; }

    /// <summary>
    /// 在会话 DFS 扫描顺序中的序号（从 0 开始）。
    /// </summary>
    public int DfsOrder { get; }

    /// <summary>
    /// 按槽位顺序排列的条码，未扫描的槽位为 null；下标 0 对应槽位 1。
    /// </summary>
    public IReadOnlyList<string?> Barcodes => _barcodes;

    public int ScannedCount { get; private set; }

    public NodeScanStatus Status =>
        ScannedCount == 0 ? NodeScanStatus.Empty :
        ScannedCount == ExpectedCount ? NodeScanStatus.Complete :
        NodeScanStatus.Partial;

    /// <summary>
    /// 第一个空槽位序号（从 1 开始），已扫满时为 null。
    /// </summary>
    public int? FirstEmptySlot
    {
        get
        {
            var index = Array.IndexOf(_barcodes, null);
            return index < 0 ? null : index + 1;
        }
    }

    public string? GetBarcode(int slotIndex)
    {
        EnsureSlotInRange(slotIndex);
        return _barcodes[slotIndex - 1];
    }

    internal void Set(int slotIndex, string value)
    {
        EnsureSlotInRange(slotIndex);
        if (_barcodes[slotIndex - 1] is not null)
        {
            throw new InvalidOperationException($"{Path} 的第 {slotIndex} 个槽位已有条码。");
        }

        _barcodes[slotIndex - 1] = value;
        ScannedCount++;
    }

    internal IReadOnlyList<string> Clear()
    {
        var cleared = _barcodes.OfType<string>().ToArray();
        Array.Clear(_barcodes);
        ScannedCount = 0;
        return cleared;
    }

    private void EnsureSlotInRange(int slotIndex)
    {
        if (slotIndex < 1 || slotIndex > ExpectedCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(slotIndex),
                slotIndex,
                $"{Path} 的槽位序号必须在 1..{ExpectedCount} 范围内。");
        }
    }
}
