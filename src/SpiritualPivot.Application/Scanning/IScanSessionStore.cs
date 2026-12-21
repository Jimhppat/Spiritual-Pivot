using SpiritualPivot.Kernel.Scanning;

namespace SpiritualPivot.Application.Scanning;

/// <summary>
/// 扫描会话应用层依赖的最小持久化端口：一个实例对应一个已打开的会话文件。
/// </summary>
public interface IScanSessionStore : IDisposable
{
    void SaveBarcode(ScanSlot slot, string value, DateTimeOffset scannedAt);

    void ClearNode(Guid nodeId);
}
