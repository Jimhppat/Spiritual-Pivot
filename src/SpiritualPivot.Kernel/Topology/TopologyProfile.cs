namespace SpiritualPivot.Kernel.Topology;

/// <summary>项目创建时确定的物理层级。数量为零的空分支仍受同一份规则约束。</summary>
public sealed record TopologyProfile(bool EnableLayer, bool EnableSlot, bool EnableFixture)
{
    public static TopologyProfile Full { get; } = new(true, true, true);

    private static readonly NodeType[] PhysicalLevels =
        [NodeType.Cabinet, NodeType.Layer, NodeType.Slot, NodeType.Fixture, NodeType.ProductPosition];

    /// <summary>按父子顺序列出所有启用的物理类型，不含项目根节点。</summary>
    public IEnumerable<NodeType> EnabledLevels => PhysicalLevels.Where(IsEnabled);

    public bool IsEnabled(NodeType type) => type switch
    {
        NodeType.Project or NodeType.Cabinet or NodeType.ProductPosition => true,
        NodeType.Layer => EnableLayer,
        NodeType.Slot => EnableSlot,
        NodeType.Fixture => EnableFixture,
        _ => false
    };

    public NodeType? GetAllowedChildType(NodeType parentType)
    {
        if (!Enum.IsDefined(parentType))
            throw new ArgumentOutOfRangeException(nameof(parentType), parentType, $"非法节点类型：{parentType}。");

        var parentFound = parentType == NodeType.Project;
        foreach (var level in PhysicalLevels)
        {
            if (!IsEnabled(level)) continue;
            if (parentFound) return level;
            parentFound = level == parentType;
        }

        return null;
    }

    public bool CanHaveChildType(NodeType parentType, NodeType childType) =>
        IsEnabled(parentType) && GetAllowedChildType(parentType) == childType;
}
