using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Drivers;

/// <summary>用已加载的驱动经总线读写点位。</summary>
public sealed class PointAccess(IBusCommunicationService service, DriverLibrary drivers) : IPointAccess
{
    public async Task<string?> ReadAsync(DeviceDefinition device, IReadOnlyList<PlcPoint> points,
        Func<IReadOnlyList<PointSample>, bool> report, CancellationToken cancellationToken)
    {
        try { return await PointReader.ReadAsync(service, drivers, device, points, report, cancellationToken).ConfigureAwait(false); }
        catch (ObjectDisposedException ex) { throw new InvalidOperationException("总线已断开，读取没有完成。", ex); }
    }

    public async Task<PointWriteResult> WriteAsync(DeviceDefinition device, PlcPoint point, PointPreset command)
    {
        try { return await PointWriter.WriteAsync(service, drivers, device, point, command).ConfigureAwait(false); }
        // 发送后断开会返回结果，到这里的都还没有发送。
        catch (ObjectDisposedException ex) { throw new InvalidOperationException("没有下发，总线已断开。", ex); }
    }
}
