using SpiritualPivot.Application.Connections;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Application.Devices;

/// <summary>一种设备型号。只说明能力并负责接入，自身不持有连接，由该型号的所有设备共用。</summary>
public interface IDeviceDriver
{
    /// <summary>写入项目文件的型号标识，发布后不得更改。</summary>
    string Model { get; }

    /// <summary>设备有几路，编号从 1 开始。</summary>
    int LineCount { get; }

    /// <summary>核对设备身份并完成握手。地址的含义由驱动解释。</summary>
    ValueTask<IDevice> AttachAsync(IBytePipe pipe, string address, CancellationToken cancellationToken);
}

/// <summary>一次连接上的一台设备，断开即作废。调用由 <see cref="BusWorker"/> 串行发起，实现不需要加锁。</summary>
public interface IDevice
{
    /// <summary>读取各路当前值。读不到的路或物理量不返回，不得用 0 或旧值顶替。</summary>
    ValueTask<IReadOnlyList<LineSample>> ReadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 下发一路的完整目标。打开输出时，缺少、不支持或超出范围的设定值须在发送前拒绝，然后先写设定值再开输出。
    /// 关闭输出不受设定值影响。失败直接抛出，不重发。
    /// </summary>
    ValueTask ApplyAsync(LineTarget target, CancellationToken cancellationToken);
}

/// <summary>设备第 Line 路的读数。</summary>
public sealed record LineSample(int Line, bool? OutputOn, IReadOnlyDictionary<Quantity, double> Values);

/// <summary>设备第 Line 路的目标。</summary>
public sealed record LineTarget(int Line, bool OutputOn, IReadOnlyDictionary<Quantity, double> Setpoints);

/// <summary>目标被明确拒绝：设备回了拒绝，或驱动在发送前判定超出范围。其他异常一律视为结果未知。</summary>
public sealed class DeviceRejectedException(string reason) : Exception(reason);

/// <summary>项目中的一台设备：挂在哪条总线、什么型号、什么地址。</summary>
public sealed record DeviceDefinition(Guid Id, string Name, Guid BusId, string Model, string Address);

/// <summary>通道对应哪台设备的第几路。这是内核标识与硬件位置唯一相遇的地方。</summary>
public sealed record ChannelBinding(Guid ChannelId, Guid DeviceId, int Line);
