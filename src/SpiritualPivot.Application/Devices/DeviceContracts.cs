using SpiritualPivot.Application.Connections;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Application.Devices;

/// <summary>设备型号驱动，负责按连接接入设备。</summary>
public interface IDeviceDriver
{
    /// <summary>写入项目文件的型号标识，发布后不得更改。</summary>
    string Model { get; }

    /// <summary>设备有几路，编号从 1 开始。</summary>
    int LineCount { get; }

    /// <summary>核对设备身份并完成握手。地址的含义由驱动解释。</summary>
    ValueTask<IDevice> AttachAsync(IBytePipe pipe, string address, CancellationToken cancellationToken);
}

/// <summary>单次连接上的设备实例，串行调用无需加锁。</summary>
public interface IDevice
{
    /// <summary>读取各路当前值，读不到的项不返回。</summary>
    ValueTask<IReadOnlyList<LineSample>> ReadAsync(CancellationToken cancellationToken);

    /// <summary>下发一路目标，开输出前先校验并写设定值。</summary>
    ValueTask ApplyAsync(LineTarget target, CancellationToken cancellationToken);
}

/// <summary>设备第 Line 路的读数。</summary>
public sealed record LineSample(int Line, bool? OutputOn, IReadOnlyDictionary<Quantity, double> Values);

/// <summary>设备第 Line 路的目标。</summary>
public sealed record LineTarget(int Line, bool OutputOn, IReadOnlyDictionary<Quantity, double> Setpoints);

/// <summary>目标被设备或驱动明确拒绝。</summary>
public sealed class DeviceRejectedException(string reason) : Exception(reason);

/// <summary>逻辑通道与设备路号的映射关系。</summary>
public sealed record ChannelBinding(Guid ChannelId, Guid DeviceId, int Line);
