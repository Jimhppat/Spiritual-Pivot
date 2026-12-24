using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Functions;

/// <summary>写一次就保持的开关，不自动重发。</summary>
public sealed class LatchingSwitch(IPointAccess access, DeviceDefinition device, PlcPoint point, TimeSpan? interval = null)
    : PointSwitch(access, device, point, interval)
{
    protected override Task<PointWriteResult> ApplyAsync(PointPreset option) => WriteAsync(option);
}
