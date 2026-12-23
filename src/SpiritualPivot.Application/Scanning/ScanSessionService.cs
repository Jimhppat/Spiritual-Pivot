using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Scanning;

namespace SpiritualPivot.Application.Scanning;

/// <summary>扫描会话协调器：先落盘再改内存。</summary>
public sealed class ScanSessionService(ScanSession session, IScanSessionStore store, IBlackBoxRecorder? blackBox = null)
{
    public ScanSession Session { get; } = session ?? throw new ArgumentNullException(nameof(session));

    private readonly IScanSessionStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>校验、落盘并记录一次扫描。</summary>
    public ScanSlot Scan(string? rawValue)
    {
        var (slot, value) = Session.PlanScan(rawValue);
        _store.SaveBarcode(slot, value, DateTimeOffset.UtcNow);
        Session.Fill(slot, value);
        var node = Session.GetNode(slot.NodeId);
        blackBox?.Record(BlackBoxCategory.Scan, BlackBoxSeverity.Info, "Scan.Recorded",
            $"录入条码 {value}（槽位 {slot.SlotIndex}/{node.ExpectedCount}）", node.NodeId, node.Path);
        return slot;
    }

    /// <summary>清空单个节点的条码以便重扫。</summary>
    public void ClearNode(Guid nodeId)
    {
        var node = Session.GetNode(nodeId);
        _store.ClearNode(nodeId);
        Session.ClearNode(nodeId);
        blackBox?.Record(BlackBoxCategory.Scan, BlackBoxSeverity.Warning, "Scan.Cleared",
            "清空节点已扫条码以重扫", node.NodeId, node.Path);
    }
}
