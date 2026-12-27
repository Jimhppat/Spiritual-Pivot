using SpiritualPivot.Kernel.Analytics;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using Xunit;
using static SpiritualPivot.Kernel.Tests.ProductionSamples;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>产量、良率、时段与分组的计算测试。</summary>
public sealed class ProductionAnalyticsTests
{
    private static readonly DateOnly Day = new(2026, 12, 27);
    private static readonly TimeZoneInfo China = TimeZoneInfo.CreateCustomTimeZone("测试+8", TimeSpan.FromHours(8), null, null);

    [Fact]
    public void Kpis_ExcludeAbortedFromYield_ButNotFromTotalOrDuration()
    {
        ProductionRecord[] records =
        [
            .. Enumerable.Range(0, 950).Select(_ => Record(ProductState.Pass, T0, minutes: 10)),
            .. Enumerable.Range(0, 30).Select(_ => Record(ProductState.Fail, T0, minutes: 10)),
            .. Enumerable.Range(0, 20).Select(_ => Record(ProductState.Aborted, T0, minutes: 60))
        ];
        var summary = Calculate(records, Day, Day);
        Assert.Equal((1000, 980, 950, 30, 20),
            (summary.Counts.Total, summary.Counts.Judged, summary.Counts.Passed, summary.Counts.Failed, summary.Counts.Aborted));
        Assert.Equal(0.9694, summary.Counts.Yield!.Value, 4);
        Assert.Equal(TimeSpan.FromMinutes(11), summary.AverageDuration);
    }

    [Fact]
    public void EmptyOrUnjudged_HasNoYield_AndStillListsEveryPeriod()
    {
        var empty = Calculate([], Day, Day.AddDays(2));
        Assert.Equal((0, null, null), (empty.Counts.Total, empty.Counts.Yield, empty.AverageDuration));
        Assert.Equal(3, empty.Buckets.Count);
        Assert.All(empty.Buckets, bucket => Assert.Equal((0, null), (bucket.Counts.Total, bucket.Counts.Yield)));
        Assert.Empty(empty.Recipes);
        Assert.Empty(empty.Groups);
        Assert.Empty(empty.Failures);
        Assert.Null(Calculate([Record(ProductState.Aborted, T0)], Day, Day).Counts.Yield);
    }

    [Fact]
    public void RunsBelongToTheLocalPeriodTheyEndedIn()
    {
        var midnight = new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.FromHours(8));
        ProductionRecord[] records =
        [
            // 前一天开始、当天零点结束，算当天。
            Record(ProductState.Pass, midnight, minutes: 600),
            Record(ProductState.Fail, midnight.AddHours(1).AddTicks(-1)),
            Record(ProductState.Pass, midnight.AddHours(1)),
            Record(ProductState.Pass, midnight.AddTicks(-1)),
            Record(ProductState.Pass, midnight.AddDays(1))
        ];
        var day = Calculate(records, Day, Day);
        Assert.Equal((24, 3), (day.Buckets.Count, day.Counts.Total));
        Assert.Equal((new ProductionCounts(1, 1, 0), new ProductionCounts(1, 0, 0)), (day.Buckets[0].Counts, day.Buckets[1].Counts));
        Assert.All(day.Buckets.Skip(2), bucket => Assert.Equal(0, bucket.Counts.Total));
        Assert.Equal(midnight, day.Buckets[0].Start);

        var days = Calculate(records, Day.AddDays(-1), Day.AddDays(1));
        Assert.Equal([1, 3, 1], days.Buckets.Select(bucket => bucket.Counts.Total));
        Assert.Equal(days.Buckets.Skip(1).Select(bucket => bucket.Start), days.Buckets.SkipLast(1).Select(bucket => bucket.End));
    }

    [Fact]
    public void DaylightSaving_KeepsRepeatedHoursApart_AndSkipsMissingOnes()
    {
        var zone = Daylight(new(1, 1, 1, 2, 0, 0));
        var spring = Hours(new(2026, 3, 1), zone);
        Assert.Equal(23, spring.Count);
        Assert.DoesNotContain(spring, bucket => bucket.Start.Hour == 2);

        var autumn = Hours(new(2026, 10, 1), zone);
        Assert.Equal(25, autumn.Count);
        var repeated = autumn.Where(bucket => bucket.Start.Hour == 1).ToArray();
        Assert.Equal([TimeSpan.FromHours(1), TimeSpan.Zero], repeated.Select(bucket => bucket.Start.Offset));

        var records = repeated.Select(bucket => Record(ProductState.Pass, bucket.Start.AddMinutes(30))).ToArray();
        var counted = ProductionAnalytics.Calculate(records, new(2026, 10, 1), new(2026, 10, 1), ProductionGranularity.Hour, zone);
        Assert.Equal([1, 1], counted.Buckets.Where(bucket => bucket.Counts.Total > 0).Select(bucket => bucket.Counts.Total));
    }

    [Fact]
    public void MissingMidnight_StartsAtTheFirstValidMoment()
    {
        var zone = Daylight(new(1, 1, 1, 0, 0, 0));
        var spring = Hours(new(2026, 3, 1), zone);
        Assert.Equal((23, 1), (spring.Count, spring[0].Start.Hour));
        var days = ProductionAnalytics.Calculate([], new(2026, 2, 28), new(2026, 3, 2), ProductionGranularity.Day, zone).Buckets;
        Assert.Equal([24, 23, 24], days.Select(bucket => (bucket.End - bucket.Start).TotalHours));
    }

    [Fact]
    public void Groups_FollowIdentity_NotNames()
    {
        var (otherProject, otherGroup) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        ProductionRecord[] records =
        [
            Record(ProductState.Pass, T0.AddMinutes(5), Context(projectName: "新名", groupPath: "新组")),
            Record(ProductState.Fail, T0, Context(projectName: "旧名", groupPath: "旧组")),
            Record(ProductState.Pass, T0, Context(projectName: "旧名", groupPath: null)),
            Record(ProductState.Pass, T0, Context(project: otherProject, projectName: "别的", group: otherGroup, groupPath: "新组")),
            Record(ProductState.Aborted, T0, Context(project: otherProject, projectName: "别的", groupPath: null))
        ];
        var groups = Calculate(records, Day, Day).Groups.ToDictionary(item => item.Group.Key);
        Assert.Equal(4, groups.Count);
        Assert.Equal((new ProductionGroup(Project, "新名", Group, "新组"), new ProductionCounts(1, 1, 0)),
            (groups[(Project, Group)].Group, groups[(Project, Group)].Counts));
        Assert.Equal("新名", groups[(Project, null)].Group.ProjectName);
        Assert.Equal((1, 1), (groups[(otherProject, otherGroup)].Counts.Total, groups[(otherProject, null)].Counts.Total));
        Assert.Equal("旧名", records[1].ProjectName);
    }

    [Fact]
    public void RecipesMatchExactly_AndFailuresAreRankedWithShares()
    {
        ProductionRecord[] records =
        [
            Record(ProductState.Pass, T0, Context(model: "X")),
            Record(ProductState.Pass, T0, Context(model: "x")),
            Record(ProductState.Pass, T0, Context(model: null)),
            Record(ProductState.Fail, T0, Context(model: "X"), measured: 11),
            Record(ProductState.Fail, T0, Context(model: "X")),
            Record(ProductState.Fail, T0, Context(model: "X")),
            Record(ProductState.Fail, T0, Context(model: "X"), quantity: Quantity.Current)
        ];
        var summary = Calculate(records, Day, Day);
        Assert.Equal([null, "X", "x"], summary.Recipes.Select(item => item.Recipe.ProductModel));
        Assert.Equal(new(1, 4, 0), summary.Recipes[1].Counts);
        Assert.Equal(
            [
                new(Quantity.Voltage, FailureDirection.High, 2, 0.5), new(Quantity.Voltage, FailureDirection.Low, 1, 0.25),
                new FailureCategory(Quantity.Current, FailureDirection.High, 1, 0.25)
            ], summary.Failures);
    }

    [Fact]
    public void MixedModesOrInvalidDates_AreRejected()
    {
        var real = Record(ProductState.Pass, T0);
        var simulated = Record(ProductState.Pass, T0, Context(simulated: true));
        Assert.Throws<ArgumentException>(() => Calculate([real, simulated], Day, Day));
        Assert.Equal(1, Calculate([real], Day, Day).Counts.Total);
        Assert.Throws<ArgumentException>(() => Calculate([], Day, Day.AddDays(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Calculate([], DateOnly.MinValue, Day));
        Assert.Throws<ArgumentOutOfRangeException>(() => Calculate([], Day, DateOnly.MaxValue));
    }

    [Fact]
    public void DuplicateRecordIdsNullElementsMaxDurationAverage_AndInvalidTextInputs_AreHandledSafely()
    {
        var id = Guid.CreateVersion7();
        var r1 = Record(ProductState.Pass, T0, Context(id: id));
        var r2 = Record(ProductState.Pass, T0.AddMinutes(1), Context(id: id));
        Assert.Throws<ArgumentException>(() => Calculate([r1, r2], Day, Day));
        Assert.Throws<ArgumentException>(() => ProductionAnalytics.ListGroups([r1, r2]));
        Assert.Throws<ArgumentException>(() => ProductionAnalytics.ListRecipes([r1, r2]));
        Assert.Throws<ArgumentException>(() => Calculate([r1, null!], Day, Day));
        Assert.Throws<ArgumentException>(() =>
            SpiritualPivot.Application.Analytics.ProductionReport.Create(new(Day, Day), [r1, r2], China));

        // 多条极大时长（约万年级 + 1 tick）求均值保持精确不溢出。
        var maxStart = DateTimeOffset.MinValue;
        var maxEnd = new DateTimeOffset(9999, 12, 29, 0, 0, 0, TimeSpan.Zero).AddTicks(1);
        var maxDay = DateOnly.FromDateTime(maxEnd.UtcDateTime);
        var expectedDuration = maxEnd - maxStart;
        var maxRecords = Enumerable.Range(0, 4)
            .Select(i => new ProductionRecord(Context(), [$"M{i}"], ProductState.Pass, maxStart, maxEnd))
            .ToArray();
        var maxSummary = ProductionAnalytics.Calculate(maxRecords, maxDay, maxDay, ProductionGranularity.Day, TimeZoneInfo.Utc);
        Assert.Equal(expectedDuration, maxSummary.AverageDuration);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SpiritualPivot.Application.Analytics.ProductionText.DurationOf(TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SpiritualPivot.Application.Analytics.ProductionText.FailureOf(Quantity.Voltage, (FailureDirection)99));
    }

    private static ProductionSummary Calculate(ProductionRecord[] records, DateOnly from, DateOnly to) =>
        ProductionAnalytics.Calculate(records, from, to, from == to ? ProductionGranularity.Hour : ProductionGranularity.Day, China);

    private static IReadOnlyList<ProductionBucket> Hours(DateOnly date, TimeZoneInfo zone) =>
        ProductionAnalytics.Calculate([], date, date, ProductionGranularity.Hour, zone).Buckets;

    // 3 月 1 日拨快一小时，10 月 1 日 2 点拨回。
    private static TimeZoneInfo Daylight(DateTime springAt)
    {
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(springAt, 3, 1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new(1, 1, 1, 2, 0, 0), 10, 1));
        return TimeZoneInfo.CreateCustomTimeZone("测试夏令时", TimeSpan.Zero, null, null, null, [rule]);
    }
}
