namespace SpiritualPivot.Kernel.Topology;

/// <summary>
/// 拓扑节点统一模型。仅包含核心身份、名称、类型与父节点引用，状态修改由 <see cref="TopologyTree"/> 统一控制。
/// </summary>
public sealed class TopologyNode
{
    public TopologyNode(Guid id, string name, NodeType type, Guid? parentId)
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

        Id = id;
        Name = normalizedName;
        Type = type;
        ParentId = parentId;
    }

    public Guid Id { get; }

    public string Name { get; private set; }

    public NodeType Type { get; }

    public Guid? ParentId { get; }

    internal void SetName(string normalizedName)
    {
        Name = normalizedName;
    }

    internal TopologyNode Clone() => new(Id, Name, Type, ParentId);
}
