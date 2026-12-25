namespace SpiritualPivot.Application.Devices;

/// <summary>按点位表读写 PLC，调用方不需要认识驱动和总线。</summary>
public interface IPointAccess
{
    /// <summary>读一轮，每次请求之间让出总线，只读不写。</summary>
    /// <param name="report">每次请求后回报，返回 false 时结束本轮。可能不在界面线程。</param>
    /// <returns>出错原因，全部读到时为空。</returns>
    /// <exception cref="InvalidOperationException">总线没有打开，或中途断开。</exception>
    Task<string?> ReadAsync(DeviceDefinition device, IReadOnlyList<PlcPoint> points,
        Func<IReadOnlyList<PointSample>, bool> report, CancellationToken cancellationToken);

    /// <summary>写入后读回核对，不自动重发；开始发送后不能取消。</summary>
    /// <exception cref="InvalidOperationException">没有下发，如总线没有打开或刚好断开。</exception>
    Task<PointWriteResult> WriteAsync(DeviceDefinition device, PlcPoint point, PointPreset command);
}

/// <summary>一个点位的读数。</summary>
/// <param name="Raw">PLC 中的原始值，没有读到时为空。</param>
public readonly record struct PointSample(PlcPoint Point, ushort[]? Raw)
{
    /// <summary>界面显示的实际值，没有读到时为空。</summary>
    public string? Text => Raw is null ? null : PointReading.TextOf(Point, Raw);
}

/// <summary>一次下发的结果与原始报文。</summary>
/// <param name="IsConfirmed">读回的值与下发的一致。</param>
public sealed record PointWriteResult(bool IsConfirmed, PointReply Reply, string Message, byte[] Sent, byte[] Received);

/// <summary>PLC 对一次写入的答复。</summary>
public enum PointReply
{
    /// <summary>没有发出去。</summary>
    NotSent,
    /// <summary>没有正常应答，不确定有没有执行。</summary>
    Missing,
    Rejected,
    Accepted
}
