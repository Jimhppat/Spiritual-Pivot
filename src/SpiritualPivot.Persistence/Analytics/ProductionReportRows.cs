using SpiritualPivot.Application.Analytics;
using SpiritualPivot.Kernel.Analytics;

namespace SpiritualPivot.Persistence.Analytics;

/// <summary>按百分比显示的数值。</summary>
internal readonly record struct Percent(double Value);

/// <summary>报表的汇总与明细行，两种格式共用。</summary>
internal static class ProductionReportRows
{
    public static readonly string[] DetailHeader =
    [
        "记录编号", "项目", "模式", "开始时间", "结束时间", "时长", "结论", "条码", "产品位", "控制组", "配方", "机种",
        "不良类型", "实测值", "下限", "上限", "单位", "不良时间", "不良阶段", "不良通道", "结束原因"
    ];

    public static IEnumerable<object?[]> Summary(ProductionReport report)
    {
        var filter = report.Filter;
        yield return ["日期", $"{filter.FromDate:yyyy-MM-dd} 至 {filter.ToDate:yyyy-MM-dd}"];
        yield return ["时区", report.TimeZone.Id];
        yield return ["项目", filter.ProjectId is { } id ? report.ProjectName ?? id.ToString("D") : "全部"];
        yield return ["模式", filter.IsSimulated is { } simulated ? ProductionText.ModeOf(simulated) : "实机和仿真，分开统计"];
        yield return ["配方", filter.Recipe is { } recipe ? ProductionText.RecipeOf(recipe) : "全部"];
        yield return ["控制组", filter.Group is { } group ? ProductionText.GroupOf(group, withProject: true) : "全部"];
        yield return ["搜索", string.IsNullOrWhiteSpace(filter.Keyword) ? "无" : filter.Keyword.Trim()];
        foreach (var mode in report.Summaries)
            foreach (var row in ModeRows(mode)) yield return row;
    }

    public static IEnumerable<object?[]> Details(ProductionReport report) => report.Records.Select(record => new object?[]
    {
        record.RecordId.ToString("D"), record.ProjectName, ProductionText.ModeOf(record.IsSimulated),
        LocalTime(record.StartedAt, report), LocalTime(record.EndedAt, report), ProductionText.DurationOf(record.Duration),
        ProductionText.OutcomeOf(record.Outcome), string.Join("; ", record.Barcodes), record.PositionPath,
        record.ControlGroupPath ?? ProductionText.Unassigned, record.RecipeName, record.ProductModel,
        record.Violation is { } item ? ProductionText.FailureOf(item.Quantity, record.FailureDirection!.Value) : null,
        record.Violation?.MeasuredValue, record.Violation?.MinLimit, record.Violation?.MaxLimit,
        record.Violation is { } value ? ProductionText.UnitOf(value.Quantity) : null,
        record.Violation is { } violation ? LocalTime(violation.At, report) : null,
        record.Violation?.StageName, record.Violation?.ChannelId.ToString("D"), record.EndReason
    });

    private static IEnumerable<object?[]> ModeRows(ProductionModeSummary mode)
    {
        var summary = mode.Summary;
        yield return [];
        yield return ["模式", ProductionText.ModeOf(mode.IsSimulated)];
        yield return ["测试总数", summary.Counts.Total];
        yield return ["判定数", summary.Counts.Judged];
        yield return ["合格", summary.Counts.Passed];
        yield return ["不良", summary.Counts.Failed];
        yield return ["中止", summary.Counts.Aborted];
        yield return ["良率", YieldOf(summary.Counts)];
        yield return ["平均时长", ProductionText.DurationOf(summary.AverageDuration)];

        yield return [];
        yield return ["时段", .. CountHeader];
        foreach (var bucket in summary.Buckets) yield return [ProductionText.BucketOf(summary, bucket), .. CountCells(bucket.Counts)];
        yield return [];
        yield return ["配方", "机种", .. CountHeader];
        foreach (var (recipe, counts) in summary.Recipes) yield return [recipe.RecipeName, recipe.ProductModel, .. CountCells(counts)];
        yield return [];
        yield return ["项目", "控制组", .. CountHeader];
        foreach (var (group, counts) in summary.Groups) yield return [group.ProjectName, ProductionText.GroupOf(group, withProject: false), .. CountCells(counts)];
        yield return [];
        yield return ["不良类型", "数量", "占比"];
        foreach (var item in summary.Failures)
            yield return [ProductionText.FailureOf(item.Quantity, item.Direction), item.Count, new Percent(item.Share)];
    }

    private static readonly object?[] CountHeader = ["测试总数", "判定数", "合格", "不良", "中止", "良率"];

    private static object?[] CountCells(ProductionCounts counts) =>
        [counts.Total, counts.Judged, counts.Passed, counts.Failed, counts.Aborted, YieldOf(counts)];

    private static object YieldOf(ProductionCounts counts) => counts.Yield is { } value ? new Percent(value) : ProductionText.Undefined;

    private static DateTime LocalTime(DateTimeOffset at, ProductionReport report) => TimeZoneInfo.ConvertTime(at, report.TimeZone).DateTime;
}
