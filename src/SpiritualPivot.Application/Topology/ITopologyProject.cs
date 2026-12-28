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

    IReadOnlyList<NodeGroup> GetControlGroups();

    IReadOnlyList<NodeGroup> GetTemperatureZones();

    IReadOnlyList<ChannelTwin> GetChannels();

    IReadOnlyList<BusDefinition> GetBuses();

    IReadOnlyList<DeviceDefinition> GetDevices();

    IReadOnlyList<PlcPoint> GetPoints();

    IReadOnlyList<ChannelBinding> GetChannelBindings();

    void Save(TopologyTree tree);

    /// <summary>
    /// 保存拓扑、条码默认值和控制组，其余配置保持不变。
    /// </summary>
    void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults, IReadOnlyList<NodeGroup> controlGroups);

    void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
        IReadOnlyList<NodeGroup> controlGroups, IReadOnlyList<ChannelTwin> channels);

    void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
        IReadOnlyList<NodeGroup> controlGroups, IReadOnlyList<NodeGroup> temperatureZones,
        IReadOnlyList<ChannelTwin> channels, IReadOnlyList<BusDefinition> buses, IReadOnlyList<DeviceDefinition> devices,
        IReadOnlyList<PlcPoint> points, IReadOnlyList<ChannelBinding> bindings);
}
