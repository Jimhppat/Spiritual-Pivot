using SpiritualPivot.Application.Devices;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>按功能找出已保存的点位。</summary>
internal static class FunctionPoints
{
    /// <returns>模块、点位和显示名称，重名时加上模块名称。</returns>
    public static IEnumerable<(DeviceDefinition Device, PlcPoint Point, string Name)> Of(TopologyProject project, PointFunction function)
    {
        var devices = project.GetDevices().ToDictionary(device => device.Id);
        var points = project.GetPoints().Where(point => point.Function == function).ToArray();
        var names = points.CountBy(point => point.Name).ToDictionary();
        return points.Select(point => (devices[point.DeviceId], point,
            names[point.Name] > 1 ? $"{devices[point.DeviceId].Name} / {point.Name}" : point.Name));
    }
}
