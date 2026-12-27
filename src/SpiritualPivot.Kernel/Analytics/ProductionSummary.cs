using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Kernel.Analytics;

/// <summary>趋势图的时间粒度。</summary>
public enum ProductionGranularity
{
    Hour,
    Day
}

/// <summary>按结论统计的测试次数。</summary>
public readonly record struct ProductionCounts(int Passed, int Failed, int Aborted)
{
    public int Total => Passed + Failed + Aborted;

    /// <summary>有质量结论的次数，不含中止。</summary>
    public int Judged => Passed + Failed;

    /// <summary>良率，没有判定过时为空。</summary>
    public double? Yield => Judged == 0 ? null : (double)Passed / Judged;
}

/// <summary>一个时段的产量，起止带当地时差。</summary>
public sealed record ProductionBucket(DateTimeOffset Start, DateTimeOffset End, ProductionCounts Counts);

/// <summary>配方名与机种，两者都相同才算同一种。</summary>
public sealed record ProductionRecipe(string RecipeName, string? ProductModel);

/// <summary>控制组归属，名称取最近一次测试的。</summary>
public sealed record ProductionGroup(Guid ProjectId, string ProjectName, Guid? GroupId, string? GroupPath)
{
    public (Guid ProjectId, Guid? GroupId) Key => (ProjectId, GroupId);
}

public sealed record RecipeProduction(ProductionRecipe Recipe, ProductionCounts Counts);

public sealed record GroupProduction(ProductionGroup Group, ProductionCounts Counts);

/// <summary>一类不良的数量及其占全部不良的比例。</summary>
public sealed record FailureCategory(Quantity Quantity, FailureDirection Direction, int Count, double Share);

/// <summary>一种运行方式在一段日期内的产能统计。</summary>
public sealed record ProductionSummary(
    ProductionCounts Counts,
    TimeSpan? AverageDuration,
    ProductionGranularity Granularity,
    IReadOnlyList<ProductionBucket> Buckets,
    IReadOnlyList<RecipeProduction> Recipes,
    IReadOnlyList<GroupProduction> Groups,
    IReadOnlyList<FailureCategory> Failures);
