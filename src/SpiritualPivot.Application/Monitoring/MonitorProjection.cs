using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Monitoring;

/// <summary>
/// 监控视图使用的单个产品位只读投影。
/// </summary>
public sealed record MonitorProductSnapshot(Guid NodeId, int PhysicalIndex);

/// <summary>
/// 一个显示分区。启用层时来源为层，否则使用柜体本身的标识和物理编号。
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
    IReadOnlyList<MonitorLayerSnapshot> Layers)
{
    public bool ShowLayerNumbers { get; init; } = true;
}

/// <summary>
/// 监控视图的项目只读投影。
/// </summary>
public sealed record MonitorProjectSnapshot(
    Guid ProjectId,
    string ProjectName,
    IReadOnlyList<MonitorCabinetSnapshot> Cabinets);

/// <summary>
/// 按真实物理顺序显示产品位，无层项目将整个柜体投影为一个无层号分区。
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
            var layerNodes = tree.Profile.EnableLayer ? GetOrderedChildren(tree, cabinetNode.Id) : [cabinetNode];
            var layers = new MonitorLayerSnapshot[layerNodes.Length];

            for (var l = 0; l < layerNodes.Length; l++)
            {
                var layerNode = layerNodes[l];
                var products = FlattenProducts(tree, layerNode.Id);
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
                Array.AsReadOnly(layers))
            {
                ShowLayerNumbers = tree.Profile.EnableLayer
            };
        }

        return new MonitorProjectSnapshot(
            tree.Root.Id,
            tree.Root.Name,
            Array.AsReadOnly(cabinets));
    }

    private static IReadOnlyList<MonitorProductSnapshot> FlattenProducts(TopologyTree tree, Guid scopeId)
    {
        var products = new List<MonitorProductSnapshot>();
        foreach (var node in tree.EnumerateDepthFirst(scopeId))
        {
            if (node.Type == NodeType.ProductPosition)
                products.Add(new MonitorProductSnapshot(node.Id, products.Count + 1));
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
