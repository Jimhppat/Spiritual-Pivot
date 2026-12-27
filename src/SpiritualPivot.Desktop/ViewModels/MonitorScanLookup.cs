using System.Data.Common;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>一个会话中各产品条码的独立副本。</summary>
internal sealed record MonitorScanSnapshot(
    Guid SessionId, Guid ProjectId, DateTimeOffset CreatedAt, IReadOnlyDictionary<Guid, IReadOnlyList<string?>> Products);

/// <summary>条码查询的输入，Active 为正在使用的会话。</summary>
internal sealed record MonitorScanSource(
    Guid ProjectId, string DatabaseFilePath, bool IsSimulated, string? ActiveFilePath, MonitorScanSnapshot? Active);

/// <summary>产品在最近会话中的全部条码槽位。</summary>
internal sealed record MonitorBarcodes(Guid SessionId, DateTimeOffset CreatedAt, IReadOnlyList<string?> Slots)
{
    public int ExpectedCount => Slots.Count;
    public int ScannedCount => Slots.Count(static slot => slot is not null);
}

/// <summary>查询结果，不完整时未命中的产品状态未知。</summary>
internal sealed record MonitorScanResult(IReadOnlyDictionary<Guid, MonitorBarcodes> Products, bool IsComplete)
{
    public static readonly MonitorScanResult Unavailable = new(new Dictionary<Guid, MonitorBarcodes>(), false);
}

/// <summary>按会话从新到旧查找每个产品的条码。</summary>
internal static class MonitorScanLookup
{
    public static MonitorScanSource Capture(TopologyProject project, bool simulated, string? activeFilePath, ScanSession? active) =>
        new(project.Root.Id, project.DatabaseFilePath, simulated,
            activeFilePath is null ? null : Path.GetFullPath(activeFilePath), active is null ? null : Copy(active));

    /// <param name="source">界面线程采集的查询输入。</param>
    /// <param name="expectedCounts">需要条码的产品及其条码数。</param>
    /// <param name="cancellationToken">逐个文件检查的取消标记。</param>
    public static MonitorScanResult Find(
        MonitorScanSource source, IReadOnlyDictionary<Guid, int> expectedCounts, CancellationToken cancellationToken)
    {
        var found = new Dictionary<Guid, MonitorBarcodes>();
        if (expectedCounts.Count == 0) return new(found, true);

        string? current = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var files = SqliteScanSessionStore.ListSessionFiles(source.DatabaseFilePath, source.IsSimulated);
            var otherDir = Path.GetFullPath(SqliteScanSessionStore.GetSessionsDirectory(source.DatabaseFilePath, !source.IsSimulated));
            if (source.Active is { } external && external.ProjectId == source.ProjectId
                && !IsInDirectory(source.ActiveFilePath, otherDir)
                && !files.Any(path => IsSameFile(path, source.ActiveFilePath)))
                Collect(external, expectedCounts, found);

            foreach (var path in files)
            {
                if (found.Count == expectedCounts.Count) break;
                cancellationToken.ThrowIfCancellationRequested();
                current = path;
                var session = source.Active is { } active && IsSameFile(path, source.ActiveFilePath)
                    ? active : Copy(SqliteScanSessionStore.ReadOnlySnapshot(path));
                if (session.ProjectId == source.ProjectId) Collect(session, expectedCounts, found);
            }

            return new(found, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DbException)
        {
            // 异常文本可能带条码，只记录类型。
            AppLog.For("监控").Warning("读取扫描会话失败：{Path}（{Error}）", current ?? source.DatabaseFilePath, ex.GetType().Name);
            return new(found, false);
        }
    }

    // 最近一次匹配即为准，清空或未扫满也不用旧条码补。
    private static void Collect(
        MonitorScanSnapshot session, IReadOnlyDictionary<Guid, int> expectedCounts, Dictionary<Guid, MonitorBarcodes> found)
    {
        foreach (var (productId, slots) in session.Products)
        {
            if (expectedCounts.TryGetValue(productId, out var expected) && slots.Count == expected)
                found.TryAdd(productId, new(session.SessionId, session.CreatedAt, slots));
        }
    }

    private static bool IsSameFile(string path, string? activeFilePath) =>
        string.Equals(Path.GetFullPath(path), activeFilePath, StringComparison.OrdinalIgnoreCase);

    private static bool IsInDirectory(string? filePath, string directory)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        var parent = Path.GetDirectoryName(Path.GetFullPath(filePath));
        return string.Equals(
            parent?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
    }

    private static MonitorScanSnapshot Copy(ScanSession session) =>
        new(session.SessionId, session.ProjectId, session.CreatedAt, session.Nodes
            .Where(static node => node.Type == NodeType.ProductPosition)
            .ToDictionary(static node => node.NodeId, static node => (IReadOnlyList<string?>)Array.AsReadOnly(node.Barcodes.ToArray())));
}
