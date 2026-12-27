using SpiritualPivot.Application.Analytics;
using SpiritualPivot.Kernel.Analytics;
using SpiritualPivot.Kernel.Products;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>配方下拉项，空值为全部。</summary>
public sealed record AnalyticsRecipeChoice(ProductionRecipe? Recipe, string Text);

/// <summary>控制组下拉项，空值为全部。</summary>
public sealed record AnalyticsGroupChoice(ProductionGroup? Group, string Text);

/// <summary>趋势图的一根柱，高度已换算好。</summary>
public sealed record AnalyticsBar(string Label, string Judged, string Yield, string Aborted, double PassHeight, double FailHeight, string Tip)
{
    public bool HasPass => PassHeight > 0;
    public bool HasFail => FailHeight > 0;
}

/// <summary>配方或控制组的一行统计。</summary>
public sealed record AnalyticsBreakdown(string Name, ProductionCounts Counts)
{
    public string Yield => ProductionText.YieldOf(Counts.Yield);
}

/// <summary>一类不良的数量与占比。</summary>
public sealed record AnalyticsFailure(string Name, int Count, double Share)
{
    public string ShareText => ProductionText.YieldOf(Share);
}

/// <summary>一种运行方式的指标、趋势与分布。</summary>
public sealed record AnalyticsSection(
    string Mode,
    bool IsSimulated,
    ProductionCounts Counts,
    string AverageDuration,
    IReadOnlyList<AnalyticsBar> Bars,
    IReadOnlyList<AnalyticsBreakdown> Recipes,
    IReadOnlyList<AnalyticsBreakdown> Groups,
    IReadOnlyList<AnalyticsFailure> Failures)
{
    public const double BarAreaHeight = 120;
    private const double MinBarHeight = 3;

    public string Yield => ProductionText.YieldOf(Counts.Yield);

    public static AnalyticsSection From(ProductionModeSummary mode, bool withProject)
    {
        var summary = mode.Summary;
        var peak = summary.Buckets.Count == 0 ? 1 : Math.Max(1, summary.Buckets.Max(static bucket => bucket.Counts.Judged));
        return new(
            ProductionText.ModeOf(mode.IsSimulated), mode.IsSimulated, summary.Counts, ProductionText.DurationOf(summary.AverageDuration),
            [.. summary.Buckets.Select(bucket => ToBar(summary, bucket, peak))],
            [.. summary.Recipes.Select(static item => new AnalyticsBreakdown(ProductionText.RecipeOf(item.Recipe), item.Counts))],
            [.. summary.Groups.Select(item => new AnalyticsBreakdown(ProductionText.GroupOf(item.Group, withProject), item.Counts))],
            [.. summary.Failures.Select(static item => new AnalyticsFailure(
                ProductionText.FailureOf(item.Quantity, item.Direction), item.Count, item.Share))]);
    }

    private static AnalyticsBar ToBar(ProductionSummary summary, ProductionBucket bucket, int peak)
    {
        var (label, counts) = (ProductionText.BucketOf(summary, bucket), bucket.Counts);
        var yield = ProductionText.YieldOf(counts.Yield);
        return new(label, $"{counts.Judged}", yield, counts.Aborted > 0 ? $"中止 {counts.Aborted}" : "",
            Height(counts.Passed), Height(counts.Failed),
            $"{label}\n判定 {counts.Judged}\n合格 {counts.Passed}\n不良 {counts.Failed}\n中止 {counts.Aborted}\n良率 {yield}");

        // 数量很少时也留出看得见的高度。
        double Height(int count) => count == 0 ? 0 : Math.Max(MinBarHeight, BarAreaHeight * count / peak);
    }
}

/// <summary>明细列表的一行。</summary>
public sealed class AnalyticsDetail
{
    public AnalyticsDetail(ProductionRecord record, TimeZoneInfo timeZone)
    {
        Record = record;
        EndedAt = TimeZoneInfo.ConvertTime(record.EndedAt, timeZone).ToString(ProductionText.TimeFormat);
        Mode = ProductionText.ModeOf(record.IsSimulated);
        IsSimulated = record.IsSimulated;
        Outcome = ProductionText.OutcomeOf(record.Outcome);
        IsFail = record.Outcome == ProductState.Fail;
        Barcodes = string.Join("; ", record.Barcodes);
        Project = record.ProjectName;
        Position = record.PositionPath;
        Group = record.ControlGroupPath ?? ProductionText.Unassigned;
        Recipe = ProductionText.RecipeOf(ProductionAnalytics.RecipeOf(record));
        Duration = ProductionText.DurationOf(record.Duration);
        var evidence = ProductionText.EvidenceOf(record);
        Reason = (evidence.Length > 0, !string.IsNullOrEmpty(record.EndReason)) switch
        {
            (true, true) => $"{evidence}；{record.EndReason}",
            (true, false) => evidence,
            (false, true) => record.EndReason!,
            _ => ""
        };
    }

    public ProductionRecord Record { get; }
    public string EndedAt { get; }
    public string Mode { get; }
    public bool IsSimulated { get; }
    public string Outcome { get; }
    public bool IsFail { get; }
    public string Barcodes { get; }
    public string Project { get; }
    public string Position { get; }
    public string Group { get; }
    public string Recipe { get; }
    public string Duration { get; }

    /// <summary>不良证据与结束原因，两者都有时都显示。</summary>
    public string Reason { get; }
}
