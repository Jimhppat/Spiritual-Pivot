using SpiritualPivot.Kernel.Can;

namespace SpiritualPivot.Application.Can;

/// <summary>硬件无关的 CAN 总线端口，由调用方负责释放。</summary>
public interface ICanBus : IAsyncDisposable
{
    /// <summary>总线关闭或进入 Bus-Off 时触发取消。</summary>
    CancellationToken Closed { get; }

    /// <summary>发送单帧，须响应取消；最多与一次接收并发。</summary>
    ValueTask SendAsync(CanFrame frame, CancellationToken cancellationToken = default);

    /// <summary>空闲时持续等待，仅在取消或致命故障时抛异常。</summary>
    ValueTask<CanFrame> ReceiveAsync(CancellationToken cancellationToken = default);
}
