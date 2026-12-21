using SpiritualPivot.Kernel.Scanning;

namespace SpiritualPivot.Application.Scanning;

/// <summary>
/// 扫描会话协调器：先校验，再落盘，落盘成功后才修改内存会话，保证界面状态与会话文件一致。
/// </summary>
public sealed class ScanSessionService(ScanSession session, IScanSessionStore store)
{
    public ScanSession Session { get; } = session ?? throw new ArgumentNullException(nameof(session));

    private readonly IScanSessionStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>
    /// 记录一次扫描并返回写入的槽位；校验失败或落盘失败时会话保持不变。
    /// </summary>
    public ScanSlot Scan(string? rawValue)
    {
        var (slot, value) = Session.PlanScan(rawValue);
        _store.SaveBarcode(slot, value, DateTimeOffset.UtcNow);
        Session.Fill(slot, value);
        return slot;
    }

    /// <summary>
    /// 清空单个节点的条码以便重扫。
    /// </summary>
    public void ClearNode(Guid nodeId)
    {
        Session.GetNode(nodeId);
        _store.ClearNode(nodeId);
        Session.ClearNode(nodeId);
    }
}
