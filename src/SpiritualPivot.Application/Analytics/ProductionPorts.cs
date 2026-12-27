using SpiritualPivot.Kernel.Analytics;

namespace SpiritualPivot.Application.Analytics;

/// <summary>按结束时间查询，含起点不含终点，空值为全部。</summary>
public sealed record ProductionQueryFilter(Guid? ProjectId, DateTimeOffset FromUtc, DateTimeOffset ToUtc, bool? IsSimulated);

/// <summary>产能记录存储，只追加不修改。</summary>
public interface IProductionRecordStore
{
    /// <summary>重复写入相同记录算成功，内容不同则拒绝。</summary>
    Task AppendAsync(ProductionRecord record, CancellationToken cancellationToken = default);

    /// <summary>返回全部匹配记录，最新的在最前。</summary>
    Task<IReadOnlyList<ProductionRecord>> QueryAsync(ProductionQueryFilter filter, CancellationToken cancellationToken = default);
}

/// <summary>产能报表导出，格式由文件扩展名决定。</summary>
public interface IProductionReportExporter
{
    Task ExportAsync(ProductionReport report, string filePath, CancellationToken cancellationToken = default);
}
