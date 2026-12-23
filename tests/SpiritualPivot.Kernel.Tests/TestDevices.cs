using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Drivers;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>测试共用的型号与延迟测量，不依赖驱动目录。</summary>
internal static class TestDevices
{
    public static readonly DeviceModel Easy302 = new("inovance-easy302", "汇川 Easy302", 247, RegisterProbe.Protocol);

    public static async Task PingAsync(IBytePipe pipe, DeviceDefinition device, CancellationToken cancellationToken) =>
        await new ModbusRtu(pipe, byte.Parse(device.Address)).ReadAsync(0, 1, cancellationToken);
}
