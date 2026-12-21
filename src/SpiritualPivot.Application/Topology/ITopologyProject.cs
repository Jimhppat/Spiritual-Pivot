using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>
/// 拓扑编辑应用层依赖的项目持久化最小端口。
/// </summary>
public interface ITopologyProject
{
    TopologyTree SnapshotTree();

    BarcodeDefaultProfile GetBarcodeDefaults();

    void Save(TopologyTree tree);

    void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults);
}
