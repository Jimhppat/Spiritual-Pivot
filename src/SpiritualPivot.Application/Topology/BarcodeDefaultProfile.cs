using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>项目级新增节点默认条码数量配置。</summary>
public sealed record BarcodeDefaultProfile(
    int CabinetCount,
    int LayerCount,
    int SlotCount,
    int FixtureCount,
    int ProductPositionCount)
{
    public static BarcodeDefaultProfile Empty { get; } = new(0, 0, 0, 0, 0);

    public int Fixture2Count { get; init; }
    public int Fixture3Count { get; init; }
    public int Fixture4Count { get; init; }
    public int Fixture5Count { get; init; }

    public int Get(NodeType type) => type switch
    {
        NodeType.Cabinet => CabinetCount,
        NodeType.Layer => LayerCount,
        NodeType.Slot => SlotCount,
        NodeType.Fixture => FixtureCount,
        NodeType.Fixture2 => Fixture2Count,
        NodeType.Fixture3 => Fixture3Count,
        NodeType.Fixture4 => Fixture4Count,
        NodeType.Fixture5 => Fixture5Count,
        NodeType.ProductPosition => ProductPositionCount,
        NodeType.Project => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, $"非法节点类型：{type}。")
    };

    public void Validate()
    {
        foreach (var type in Enum.GetValues<NodeType>())
            TopologyTree.ValidateBarcodeCount(type, Get(type), $"{type}DefaultCount");
    }
}
