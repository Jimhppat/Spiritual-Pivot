using SpiritualPivot.Kernel.Scanning;

namespace SpiritualPivot.Application.Scanning;

/// <summary>扫描会话持久化端口，对应单个会话文件。</summary>
public interface IScanSessionStore : IDisposable
{
    void SaveBarcode(ScanSlot slot, string value, DateTimeOffset scannedAt);

    void ClearNode(Guid nodeId);
}
