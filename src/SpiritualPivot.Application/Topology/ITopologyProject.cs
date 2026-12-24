using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>
/// 拓扑编辑应用层依赖的项目持久化最小端口。
/// </summary>
public interface ITopologyProject
{
    TopologyTree SnapshotTree();

    BarcodeDefaultProfile GetBarcodeDefaults();

    IReadOnlyList<ControlGroup> GetControlGroups();

    IReadOnlyList<ChannelTwin> GetChannels();

    IReadOnlyList<BusDefinition> GetBuses();

    IReadOnlyList<DeviceDefinition> GetDevices();

    IReadOnlyList<PlcPoint> GetPoints();

    IReadOnlyList<PointBinding> GetBindings();

    void Save(TopologyTree tree);

    /// <summary>
    /// 保存拓扑、项目级条码默认值和控制组，三者一起提交。
    /// </summary>
    void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults, IReadOnlyList<ControlGroup> controlGroups);

    void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
        IReadOnlyList<ControlGroup> controlGroups, IReadOnlyList<ChannelTwin> channels);

    void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
        IReadOnlyList<ControlGroup> controlGroups, IReadOnlyList<ChannelTwin> channels, IReadOnlyList<BusDefinition> buses,
        IReadOnlyList<DeviceDefinition> devices, IReadOnlyList<PlcPoint> points, IReadOnlyList<PointBinding> bindings);
}
