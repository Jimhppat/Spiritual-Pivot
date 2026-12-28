namespace SpiritualPivot.Kernel.Topology;

/// <summary>项目级可选中间层开关配置。</summary>
public sealed record TopologyProfile(bool EnableLayer, bool EnableSlot, bool EnableFixture)
{
    public const int MaxNestedFixtures = 5;

    public static TopologyProfile Full { get; } = new(true, true, true);

    private static readonly NodeType[] PhysicalLevels =
    [
        NodeType.Cabinet, NodeType.Layer, NodeType.Slot,
        NodeType.Fixture, NodeType.Fixture2, NodeType.Fixture3, NodeType.Fixture4, NodeType.Fixture5,
        NodeType.ProductPosition
    ];

    /// <summary>治具可以逐级嵌套，各处层数可以不同。</summary>
    public bool AllowNestedFixtures { get; init; }

    public int MaxFixtureLevels => !EnableFixture ? 0 : AllowNestedFixtures ? MaxNestedFixtures : 1;

    /// <summary>下面直接放治具或产品位的物理类型。</summary>
    public NodeType FixtureHolder => EnableSlot ? NodeType.Slot : EnableLayer ? NodeType.Layer : NodeType.Cabinet;

    /// <summary>按父子顺序列出所有启用的物理类型，不含项目根节点。</summary>
    public IEnumerable<NodeType> EnabledLevels => PhysicalLevels.Where(IsEnabled);

    /// <summary>治具套指定层数时，柜体到产品位的类型。</summary>
    public IReadOnlyList<NodeType> PathWith(int fixtureLevels)
    {
        var minimum = AllowNestedFixtures ? 0 : MaxFixtureLevels;
        if (fixtureLevels < minimum || fixtureLevels > MaxFixtureLevels)
            throw new ArgumentOutOfRangeException(nameof(fixtureLevels), fixtureLevels,
                $"治具层数应为 {minimum} 到 {MaxFixtureLevels}。");

        return [.. PhysicalLevels.Where(type => IsEnabled(type) && type.FixtureLevel() <= fixtureLevels)];
    }

    /// <summary>治具套指定层数时，上级下面到产品位的类型。</summary>
    public IReadOnlyList<NodeType> FixturePath(int fixtureLevels) =>
        [.. PathWith(fixtureLevels).SkipWhile(type => type != FixtureHolder).Skip(1)];

    public bool IsEnabled(NodeType type) => type switch
    {
        NodeType.Project or NodeType.Cabinet or NodeType.ProductPosition => true,
        NodeType.Layer => EnableLayer,
        NodeType.Slot => EnableSlot,
        _ => type.FixtureLevel() is > 0 and var level && level <= MaxFixtureLevels
    };

    /// <summary>首选的直接下级类型，最低层级为空。</summary>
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

    /// <summary>可以选用的直接下级类型，首选在前。</summary>
    public IReadOnlyList<NodeType> GetAllowedChildTypes(NodeType parentType) =>
        [.. PhysicalLevels.Where(type => CanHaveChildType(parentType, type))];

    public bool CanHaveChildType(NodeType parentType, NodeType childType)
    {
        if (!IsEnabled(parentType) || GetAllowedChildType(parentType) is not { } next) return false;
        return next == childType ||
               AllowNestedFixtures && next.FixtureLevel() > 0 && childType == NodeType.ProductPosition;
    }
}
