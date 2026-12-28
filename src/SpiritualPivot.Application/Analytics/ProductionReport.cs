using SpiritualPivot.Kernel.Analytics;

namespace SpiritualPivot.Application.Analytics;

/// <summary>报表的全部筛选条件，空值为全部。</summary>
public sealed record ProductionReportFilter(
    DateOnly FromDate,
    DateOnly ToDate,
    Guid? ProjectId = null,
    bool? IsSimulated = null,
    ProductionRecipe? Recipe = null,
    ProductionGroup? Group = null,
    string? Keyword = null)
{
    /// <summary>按配方、控制组和关键字筛选已读出的记录。</summary>
    public bool Matches(ProductionRecord record) =>
        Matches(record, string.IsNullOrWhiteSpace(Keyword) ? null : Keyword.Trim());

    internal bool Matches(ProductionRecord record, string? trimmedKeyword)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (ProjectId is { } project && record.ProjectId != project) return false;
        if (IsSimulated is { } simulated && record.IsSimulated != simulated) return false;
        if (Recipe is not null && ProductionAnalytics.RecipeOf(record) != Recipe) return false;
        if (Group is not null && (record.ProjectId, record.ControlGroupId) != Group.Key) return false;
        if (trimmedKeyword is null) return true;

        return record.PositionPath.Contains(trimmedKeyword, StringComparison.OrdinalIgnoreCase)
            || record.Barcodes.Any(value => value.Contains(trimmedKeyword, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>一种运行方式的统计，实机和仿真始终分开。</summary>
public sealed record ProductionModeSummary(bool IsSimulated, ProductionSummary Summary);

/// <summary>页面和导出共用的一份完整报表。</summary>
public sealed class ProductionReport
{
    private ProductionReport(
        ProductionReportFilter filter, TimeZoneInfo timeZone, string? projectName,
        IReadOnlyList<ProductionRecord> records, IReadOnlyList<ProductionModeSummary> summaries) =>
        (Filter, TimeZone, ProjectName, Records, Summaries) = (filter, timeZone, projectName, records, summaries);

    public ProductionReportFilter Filter { get; }
    public TimeZoneInfo TimeZone { get; }

    /// <summary>所选项目最近的名称，全部项目时为空。</summary>
    public string? ProjectName { get; }

    /// <summary>筛选后的全部记录，顺序与读出时一致。</summary>
    public IReadOnlyList<ProductionRecord> Records { get; }
    public IReadOnlyList<ProductionModeSummary> Summaries { get; }

    public static ProductionReport Create(ProductionReportFilter filter, IEnumerable<ProductionRecord> loaded, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(loaded);
        var (from, to) = ProductionAnalytics.GetRange(filter.FromDate, filter.ToDate, timeZone);
        var source = ValidateRecords(loaded);
        var keyword = string.IsNullOrWhiteSpace(filter.Keyword) ? null : filter.Keyword.Trim();
        var records = source.Where(record => record.EndedAt >= from && record.EndedAt < to && filter.Matches(record, keyword)).ToArray();
        var granularity = filter.FromDate == filter.ToDate ? ProductionGranularity.Hour : ProductionGranularity.Day;
        bool[] modes = filter.IsSimulated is { } simulated ? [simulated] : [false, true];
        var projectName = filter.ProjectId is { } id ? FindLatestProjectName(source, id) : null;

        return new(filter, timeZone, projectName, Array.AsReadOnly(records),
        [
            .. modes.Select(mode => new ProductionModeSummary(mode, ProductionAnalytics.Calculate(
                records.Where(record => record.IsSimulated == mode), filter.FromDate, filter.ToDate, granularity, timeZone)))
        ]);
    }

    private static ProductionRecord[] ValidateRecords(IEnumerable<ProductionRecord> loaded)
    {
        var list = new List<ProductionRecord>();
        var ids = new HashSet<Guid>();
        foreach (var record in loaded)
        {
            if (record is null) throw new ArgumentException("产能记录列表包含空项。", nameof(loaded));
            if (!ids.Add(record.RecordId)) throw new ArgumentException("产能记录包含重复的测试标识。", nameof(loaded));
            list.Add(record);
        }
        return [.. list];
    }

    private static string? FindLatestProjectName(ProductionRecord[] source, Guid projectId)
    {
        ProductionRecord? latest = null;
        foreach (var record in source)
        {
            if (record.ProjectId != projectId) continue;
            if (latest is null
                || record.StartedAt > latest.StartedAt
                || (record.StartedAt == latest.StartedAt && record.RecordId.CompareTo(latest.RecordId) > 0))
                latest = record;
        }
        return latest?.ProjectName;
    }
}
