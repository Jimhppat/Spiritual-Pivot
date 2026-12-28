namespace SpiritualPivot.Kernel.Topology;

/// <summary>拓扑节点类型（枚举值用于持久化，禁改）。</summary>
public enum NodeType
{
    Project = 1,
    Cabinet = 2,
    Layer = 3,
    Slot = 4,
    Fixture = 5,
    ProductPosition = 6,
    Fixture2 = 7,
    Fixture3 = 8,
    Fixture4 = 9,
    Fixture5 = 10
}

/// <summary>节点类型的显示名称与治具级别。</summary>
public static class NodeTypes
{
    public static string LabelOf(NodeType type) => type switch
    {
        NodeType.Project => "项目",
        NodeType.Cabinet => "柜体",
        NodeType.Layer => "层",
        NodeType.Slot => "槽位",
        NodeType.Fixture => "治具",
        NodeType.Fixture2 => "二级治具",
        NodeType.Fixture3 => "三级治具",
        NodeType.Fixture4 => "四级治具",
        NodeType.Fixture5 => "五级治具",
        NodeType.ProductPosition => "产品位",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, $"非法节点类型：{type}。")
    };

    /// <summary>从外到内第几级治具，不是治具时为 0。</summary>
    public static int FixtureLevel(this NodeType type) => type switch
    {
        NodeType.Fixture => 1,
        >= NodeType.Fixture2 and <= NodeType.Fixture5 => type - NodeType.Fixture2 + 2,
        _ => 0
    };
}
