using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Monitoring;

/// <summary>
/// 监控视图使用的单个产品位只读投影。
/// </summary>
public sealed record MonitorProductSnapshot(Guid NodeId, int PhysicalIndex);

/// <summary>
/// 监控视图使用的单层只读投影：将层下的槽位与治具按物理编号升序扁平化为有序产品位列表。
/// </summary>
public sealed record MonitorLayerSnapshot(
    Guid LayerId,
    int Position,
    string Name,
    IReadOnlyList<MonitorProductSnapshot> Products);

/// <summary>
/// 监控视图使用的单个柜体只读投影。
/// </summary>
public sealed record MonitorCabinetSnapshot(
    Guid CabinetId,
    int Position,
    string Name,
    IReadOnlyList<MonitorLayerSnapshot> Layers);

/// <summary>
/// 监控视图的项目只读投影。
/// </summary>
public sealed record MonitorProjectSnapshot(
    Guid ProjectId,
    string ProjectName,
    IReadOnlyList<MonitorCabinetSnapshot> Cabinets);

/// <summary>
/// 从六层物理拓扑树生成监控视图只读投影：严格按各层级物理编号升序排列，并将槽位和治具扁平化为层下产品位序列。
/// </summary>
public static class MonitorProjection
{
    public static MonitorProjectSnapshot Build(TopologyTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);

        var cabinetNodes = GetOrderedChildren(tree, tree.Root.Id);
        var cabinets = new MonitorCabinetSnapshot[cabinetNodes.Length];

        for (var c = 0; c < cabinetNodes.Length; c++)
        {
            var cabinetNode = cabinetNodes[c];
            var layerNodes = GetOrderedChildren(tree, cabinetNode.Id);
            var layers = new MonitorLayerSnapshot[layerNodes.Length];

            for (var l = 0; l < layerNodes.Length; l++)
            {
                var layerNode = layerNodes[l];
                var products = FlattenLayerProducts(tree, layerNode.Id);
                layers[l] = new MonitorLayerSnapshot(
                    layerNode.Id,
                    tree.GetPosition(layerNode.Id),
                    layerNode.Name,
                    products);
            }

            cabinets[c] = new MonitorCabinetSnapshot(
                cabinetNode.Id,
                tree.GetPosition(cabinetNode.Id),
                cabinetNode.Name,
                Array.AsReadOnly(layers));
        }

        return new MonitorProjectSnapshot(
            tree.Root.Id,
            tree.Root.Name,
            Array.AsReadOnly(cabinets));
    }

    private static IReadOnlyList<MonitorProductSnapshot> FlattenLayerProducts(TopologyTree tree, Guid layerId)
    {
        var products = new List<MonitorProductSnapshot>();
        var slotNodes = GetOrderedChildren(tree, layerId);

        foreach (var slot in slotNodes)
        {
            var fixtureNodes = GetOrderedChildren(tree, slot.Id);
            foreach (var fixture in fixtureNodes)
            {
                var positionNodes = GetOrderedChildren(tree, fixture.Id);
                foreach (var product in positionNodes)
                {
                    products.Add(new MonitorProductSnapshot(product.Id, products.Count + 1));
                }
            }
        }

        return products.Count == 0
            ? Array.Empty<MonitorProductSnapshot>()
            : Array.AsReadOnly(products.ToArray());
    }

    private static TopologyNode[] GetOrderedChildren(TopologyTree tree, Guid parentId)
    {
        var children = tree.GetChildren(parentId);
        if (children.Count == 0)
        {
            return Array.Empty<TopologyNode>();
        }

        var ordered = new TopologyNode[children.Count];
        for (var i = 0; i < children.Count; i++)
        {
            ordered[i] = children[i];
        }

        Array.Sort(ordered, (left, right) => tree.GetPosition(left.Id).CompareTo(tree.GetPosition(right.Id)));
        return ordered;
    }
}
