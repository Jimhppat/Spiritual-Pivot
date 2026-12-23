using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Drivers;

/// <summary>用已加载的驱动经总线读写点位。</summary>
public sealed class PointAccess(IBusCommunicationService service, DriverLibrary drivers) : IPointAccess
{
    public Task<string?> ReadAsync(DeviceDefinition device, IReadOnlyList<PlcPoint> points,
        Func<IReadOnlyList<PointSample>, bool> report, CancellationToken cancellationToken) =>
        PointReader.ReadAsync(service, drivers, device, points, report, cancellationToken);

    public Task<PointWriteResult> WriteAsync(DeviceDefinition device, PlcPoint point, PointPreset command) =>
        PointWriter.WriteAsync(service, drivers, device, point, command);
}
