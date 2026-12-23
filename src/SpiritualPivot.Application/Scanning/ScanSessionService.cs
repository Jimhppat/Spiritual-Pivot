using SpiritualPivot.Kernel.Scanning;

namespace SpiritualPivot.Application.Scanning;

/// <summary>扫描会话协调器：先落盘再改内存。</summary>
public sealed class ScanSessionService(ScanSession session, IScanSessionStore store)
{
    public ScanSession Session { get; } = session ?? throw new ArgumentNullException(nameof(session));

    private readonly IScanSessionStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>校验、落盘并记录一次扫描。</summary>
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
