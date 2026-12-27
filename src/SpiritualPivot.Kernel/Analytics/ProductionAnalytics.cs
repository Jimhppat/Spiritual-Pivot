using SpiritualPivot.Kernel.Products;

namespace SpiritualPivot.Kernel.Analytics;

/// <summary>由产能记录计算产量、良率与分布。</summary>
public static class ProductionAnalytics
{
    /// <summary>统计一段日期，首尾两天都包含。</summary>
    public static ProductionSummary Calculate(
        IEnumerable<ProductionRecord> records, DateOnly fromDate, DateOnly toDate, ProductionGranularity granularity, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (!Enum.IsDefined(granularity)) throw new ArgumentOutOfRangeException(nameof(granularity), granularity, "未知的时间粒度。");
        var (from, to) = GetRange(fromDate, toDate, timeZone);

        var all = ValidateRecords(records);
        var items = all.Where(record => record.EndedAt >= from && record.EndedAt < to).ToArray();
        if (items.Any(record => record.IsSimulated != items[0].IsSimulated))
            throw new ArgumentException("实机和仿真的记录不能合并统计。", nameof(records));

        return new(
            Count(items),
            AverageDuration(items),
            granularity,
            CountBuckets(items, GetBoundaries(fromDate, toDate, granularity, timeZone)),
            CountRecipes(items),
            CountGroups(items),
            CountFailures(items));
    }

    /// <summary>当地日期对应的时间范围，不含终点。</summary>
    public static (DateTimeOffset From, DateTimeOffset To) GetRange(DateOnly fromDate, DateOnly toDate, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        if (fromDate > toDate) throw new ArgumentException("开始日期不能晚于结束日期。", nameof(fromDate));
        // 首尾各留一天，换算时差时不越界。
        if (fromDate == DateOnly.MinValue || toDate >= DateOnly.MaxValue.AddDays(-1))
            throw new ArgumentOutOfRangeException(nameof(toDate), toDate, "日期超出可统计的范围。");
        return (StartOfDay(fromDate, timeZone), StartOfDay(toDate.AddDays(1), timeZone));
    }

    /// <summary>列出出现过的控制组，每组取最近的名称。</summary>
    public static IReadOnlyList<ProductionGroup> ListGroups(IEnumerable<ProductionRecord> records)
    {
        var valid = ValidateRecords(records);
        var groups = new List<ProductionGroup>();
        foreach (var project in valid.GroupBy(static record => record.ProjectId))
        {
            var projectName = Latest(project).ProjectName;
            groups.AddRange(project.GroupBy(static record => record.ControlGroupId)
                .Select(group => new ProductionGroup(project.Key, projectName, group.Key, Latest(group).ControlGroupPath)));
        }

        return [.. groups.OrderBy(static group => group.ProjectName, StringComparer.Ordinal).ThenBy(static group => group.ProjectId)
            .ThenBy(static group => group.GroupPath, StringComparer.Ordinal).ThenBy(static group => group.GroupId)];
    }

    /// <summary>列出出现过的配方与机种。</summary>
    public static IReadOnlyList<ProductionRecipe> ListRecipes(IEnumerable<ProductionRecord> records)
    {
        var valid = ValidateRecords(records);
        return [.. valid.Select(RecipeOf).Distinct()
            .OrderBy(static recipe => recipe.RecipeName, StringComparer.Ordinal)
            .ThenBy(static recipe => recipe.ProductModel, StringComparer.Ordinal)];
    }

    public static ProductionRecipe RecipeOf(ProductionRecord record) => new(record.RecipeName, record.ProductModel);

    private static ProductionRecord[] ValidateRecords(IEnumerable<ProductionRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var list = new List<ProductionRecord>();
        var ids = new HashSet<Guid>();
        foreach (var record in records)
        {
            if (record is null) throw new ArgumentException("产能记录列表包含空项。", nameof(records));
            if (!ids.Add(record.RecordId)) throw new ArgumentException("产能记录包含重复的测试标识。", nameof(records));
            list.Add(record);
        }
        return [.. list];
    }

    private static TimeSpan? AverageDuration(ProductionRecord[] items)
    {
        if (items.Length == 0) return null;
        var totalTicks = 0m;
        foreach (var record in items) totalTicks += record.Duration.Ticks;
        return TimeSpan.FromTicks((long)Math.Round(totalTicks / items.Length, MidpointRounding.AwayFromZero));
    }

    private static ProductionRecord Latest(IEnumerable<ProductionRecord> records) =>
        records.MaxBy(static record => (record.StartedAt, record.RecordId))!;

    private static ProductionCounts Count(IEnumerable<ProductionRecord> records)
    {
        var (passed, failed, aborted) = (0, 0, 0);
        foreach (var record in records)
        {
            if (record.Outcome == ProductState.Pass) passed++;
            else if (record.Outcome == ProductState.Fail) failed++;
            else aborted++;
        }

        return new(passed, failed, aborted);
    }

    private static RecipeProduction[] CountRecipes(ProductionRecord[] items)
    {
        var counts = items.GroupBy(RecipeOf).ToDictionary(static group => group.Key, Count);
        return [.. ListRecipes(items).Select(recipe => new RecipeProduction(recipe, counts[recipe]))];
    }

    private static GroupProduction[] CountGroups(ProductionRecord[] items)
    {
        var counts = items.GroupBy(static record => (record.ProjectId, record.ControlGroupId)).ToDictionary(static group => group.Key, Count);
        return [.. ListGroups(items).Select(group => new GroupProduction(group, counts[group.Key]))];
    }

    private static FailureCategory[] CountFailures(ProductionRecord[] items)
    {
        var failures = items.Where(static record => record.Outcome == ProductState.Fail).ToArray();
        return [.. failures.GroupBy(static record => (record.Violation!.Quantity, Direction: record.FailureDirection!.Value))
            .Select(group => new FailureCategory(group.Key.Quantity, group.Key.Direction, group.Count(), (double)group.Count() / failures.Length))
            .OrderByDescending(static category => category.Count)
            .ThenBy(static category => category.Quantity).ThenBy(static category => category.Direction)];
    }

    private static ProductionBucket[] CountBuckets(ProductionRecord[] items, List<DateTimeOffset> boundaries)
    {
        var groups = items.ToLookup(record =>
        {
            var index = boundaries.BinarySearch(record.EndedAt);
            return index >= 0 ? index : ~index - 1;
        });
        return [.. Enumerable.Range(0, boundaries.Count - 1)
            .Select(index => new ProductionBucket(boundaries[index], boundaries[index + 1], Count(groups[index])))];
    }

    private static List<DateTimeOffset> GetBoundaries(DateOnly fromDate, DateOnly toDate, ProductionGranularity granularity, TimeZoneInfo timeZone)
    {
        var (from, to) = GetRange(fromDate, toDate, timeZone);
        var boundaries = new List<DateTimeOffset> { from };
        if (granularity == ProductionGranularity.Day)
        {
            for (var date = fromDate.AddDays(1); date <= toDate; date = date.AddDays(1)) Add(StartOfDay(date, timeZone));
        }
        else
        {
            // 按实际经过的时间推进，重复的小时各算各的。
            for (var next = NextHour(from); next < to; next = NextHour(next)) Add(next);
        }

        Add(to);
        return boundaries;

        DateTimeOffset NextHour(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at.AddTicks(TimeSpan.TicksPerHour - at.TimeOfDay.Ticks % TimeSpan.TicksPerHour), timeZone);

        // 个别时区整天被跳过，不产生空时段。
        void Add(DateTimeOffset at) { if (at > boundaries[^1]) boundaries.Add(at); }
    }

    private static DateTimeOffset StartOfDay(DateOnly date, TimeZoneInfo timeZone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        // 夏令时可能跳过零点，取当天最早的有效时刻。
        while (timeZone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = timeZone.IsAmbiguousTime(local) ? timeZone.GetAmbiguousTimeOffsets(local).Max() : timeZone.GetUtcOffset(local);
        return new(local, offset);
    }
}
