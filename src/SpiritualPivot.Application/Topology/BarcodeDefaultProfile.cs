using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>
/// 项目级条码默认值。默认值只用于新增节点，已有节点仍由自身的 BarcodeCount 决定。
/// </summary>
public sealed record BarcodeDefaultProfile(
    int CabinetCount,
    int LayerCount,
    int SlotCount,
    int FixtureCount,
    int ProductPositionCount)
{
    public static BarcodeDefaultProfile Empty { get; } = new(0, 0, 0, 0, 0);

    public int Get(NodeType type) => type switch
    {
        NodeType.Cabinet => CabinetCount,
        NodeType.Layer => LayerCount,
        NodeType.Slot => SlotCount,
        NodeType.Fixture => FixtureCount,
        NodeType.ProductPosition => ProductPositionCount,
        NodeType.Project => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, $"非法节点类型：{type}。")
    };

    public void Validate()
    {
        ValidateCount(NodeType.Cabinet, CabinetCount);
        ValidateCount(NodeType.Layer, LayerCount);
        ValidateCount(NodeType.Slot, SlotCount);
        ValidateCount(NodeType.Fixture, FixtureCount);
        ValidateCount(NodeType.ProductPosition, ProductPositionCount);
    }

    private static void ValidateCount(NodeType type, int count)
    {
        TopologyTree.ValidateBarcodeCount(type, count, $"{type}DefaultCount");
    }
}
