namespace SpiritualPivot.Kernel.Topology;

/// <summary>拓扑节点模型，修改由 TopologyTree 控制。</summary>
public sealed class TopologyNode
{
    public TopologyNode(Guid id, string name, NodeType type, Guid? parentId, int barcodeCount = 0)
    {
        TopologyTree.ValidateNodeId(id, nameof(id));

        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, $"非法节点类型：{type}。");
        }

        var normalizedName = TopologyTree.NormalizeName(name, nameof(name));

        if (type == NodeType.Project)
        {
            if (parentId is not null)
            {
                throw new ArgumentException("Project 根节点的 ParentId 必须为 null。", nameof(parentId));
            }
        }
        else
        {
            if (parentId is null)
            {
                throw new ArgumentException($"非根节点类型 {type} 必须具有合法的 ParentId。", nameof(parentId));
            }

            TopologyTree.ValidateNodeId(parentId.Value, nameof(parentId));

            if (parentId == id)
            {
                throw new ArgumentException("节点不允许将自身设置为父节点。", nameof(parentId));
            }
        }

        TopologyTree.ValidateBarcodeCount(type, barcodeCount, nameof(barcodeCount));

        Id = id;
        Name = normalizedName;
        Type = type;
        ParentId = parentId;
        BarcodeCount = barcodeCount;
    }

    public Guid Id { get; }

    public string Name { get; private set; }

    public NodeType Type { get; }

    public Guid? ParentId { get; }

    /// <summary>节点条码数（0..64，根节点恒为 0）。</summary>
    public int BarcodeCount { get; private set; }

    internal void SetName(string normalizedName)
    {
        Name = normalizedName;
    }

    internal void SetBarcodeCount(int barcodeCount)
    {
        BarcodeCount = barcodeCount;
    }

    internal TopologyNode Clone() => new(Id, Name, Type, ParentId, BarcodeCount);
}
