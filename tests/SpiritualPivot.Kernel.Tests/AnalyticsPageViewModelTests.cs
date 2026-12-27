using SpiritualPivot.Application.Analytics;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Analytics;
using SpiritualPivot.Kernel.Products;
using Xunit;
using static SpiritualPivot.Kernel.Tests.ProductionSamples;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>产能分析页的自动刷新、筛选与取消测试。</summary>
public sealed class AnalyticsPageViewModelTests
{
    private static readonly TimeZoneInfo China = TimeZoneInfo.CreateCustomTimeZone("测试+8", TimeSpan.FromHours(8), null, null);
    private readonly FakeStore _store = new();
    private readonly FakeExporter _exporter = new();
    private readonly FakeTime _time = new(T0);
    private readonly AnalyticsPageViewModel _page;

    public AnalyticsPageViewModelTests() => _page = new(_store, _exporter, China, _time);

    [Fact]
    public async Task Defaults_AreToday_CurrentProject_RealProduction()
    {
        await Open(Project);
        var query = Assert.Single(_store.Queries);
        Assert.Equal((Project, false), (query.ProjectId, query.IsSimulated));
        Assert.Equal((Local(27), Local(28)), (query.FromUtc, query.ToUtc));
        Assert.True(_page.IsToday);
        Assert.Equal(("暂无记录", false, 24), (_page.Notice, _page.CanExport, _page.Sections.Single().Bars.Count));
    }

    [Fact]
    public async Task WithoutProject_NothingIsQueried_UntilAllProjectsIsChosen()
    {
        _store.Records = [Record(ProductState.Pass, T0)];
        await Open(null);
        Assert.Empty(_store.Queries);
        Assert.Equal(("未打开项目", null), (_page.Notice, _page.Report));

        _page.ScopeIndex = 1;
        await _page.Refreshing;
        Assert.Null(Assert.Single(_store.Queries).ProjectId);
        Assert.True(_page.CanExport);
        Assert.Equal("产线 · A组", _page.Groups[1].Text);
    }

    [Fact]
    public async Task DatesScopeAndMode_ReloadAutomatically_AndInvalidDatesDoNot()
    {
        await Open(Project);
        _page.UsePreset(7);
        await _page.Refreshing;
        Assert.Equal((Local(21), Local(28)), (_store.Queries[^1].FromUtc, _store.Queries[^1].ToUtc));
        Assert.Equal(7, _page.Sections.Single().Bars.Count);
        _page.UsePreset(30);
        await _page.Refreshing;
        Assert.Equal(new DateTime(2026, 11, 28), _page.FromDate);

        _page.ModeIndex = 2;
        await _page.Refreshing;
        Assert.Null(_store.Queries[^1].IsSimulated);
        Assert.Equal([false, true], _page.Sections.Select(section => section.IsSimulated));

        var count = _store.Queries.Count;
        _page.FromDate = new(2026, 12, 30);
        Assert.Equal((count, null, "开始日期不能晚于结束日期"), (_store.Queries.Count, _page.Report, _page.Notice));
        _page.FromDate = null;
        Assert.Equal("请选择日期", _page.Notice);
        _page.FromDate = new(2026, 12, 20);
        await _page.Refreshing;
        Assert.Equal((count + 1, Local(20)), (_store.Queries.Count, _store.Queries[^1].FromUtc));
        Assert.False(_page.IsLast30Days);
    }

    [Fact]
    public async Task ReenteringAfterMidnight_MovesPresets_ButKeepsCustomDates()
    {
        await Open(Project);
        _page.Deactivate();
        _time.Now = T0.AddDays(1);
        await Open(Project);
        Assert.Equal((2, Local(28)), (_store.Queries.Count, _store.Queries[^1].FromUtc));

        _page.FromDate = new(2026, 12, 1);
        await _page.Refreshing;
        _page.Deactivate();
        _time.Now = T0.AddDays(2);
        await Open(Project);
        Assert.Equal((Local(1), Local(29)), (_store.Queries[^1].FromUtc, _store.Queries[^1].ToUtc));
    }

    [Fact]
    public async Task RecipeAndGroup_FilterInMemoryByIdentity_AndResetWhenGone()
    {
        var other = Guid.CreateVersion7();
        _store.Records =
        [
            Record(ProductState.Pass, T0, Context(recipe: "老化", model: "X")),
            Record(ProductState.Fail, T0, Context(recipe: "老化", model: "x")),
            Record(ProductState.Pass, T0, Context(recipe: "老化2", model: "X", group: other)),
            Record(ProductState.Pass, T0, Context(recipe: "老化", model: "X", groupPath: null))
        ];
        await Open(Project);
        Assert.Equal((4, 4), (_page.Recipes.Count, _page.Groups.Count));

        _page.SelectedRecipe = _page.Recipes.Single(item => item.Recipe == new ProductionRecipe("老化", "X"));
        await _page.Refreshing;
        Assert.Equal((2, 4, 4), (_page.Details.Count, _page.Recipes.Count, _page.Groups.Count));
        _page.SelectedGroup = _page.Groups.Single(item => item.Group is { GroupId: null });
        await _page.Refreshing;
        Assert.Null(Assert.Single(_page.Details).Record.ControlGroupId);
        Assert.Equal(1, _page.Sections.Single().Counts.Total);
        Assert.Single(_store.Queries);

        // 下拉框写回空值不影响选择。
        _page.SelectedRecipe = null;
        _page.Refresh();
        await _page.Refreshing;
        Assert.Equal(("X", 1), (_page.SelectedRecipe!.Recipe!.ProductModel, _page.Details.Count));

        _store.Records = [Record(ProductState.Pass, T0, Context(recipe: "新配方"))];
        _page.Refresh();
        await _page.Refreshing;
        Assert.Equal((null, null, 1), (_page.SelectedRecipe!.Recipe, _page.SelectedGroup!.Group, _page.Details.Count));
    }

    [Fact]
    public async Task Keyword_IsLiteral_CaseInsensitive_AndDebounced()
    {
        _store.Records =
        [
            Record(ProductState.Pass, T0, Context(position: "柜1 / 位1"), barcodes: ["AB%1", "CD_2"]),
            Record(ProductState.Pass, T0, Context(position: "Rack9 / 位2"), barcodes: ["ABX1"])
        ];
        await Open(Project);
        foreach (var (keyword, expected) in new[] { ("b%1", 1), ("d_2", 1), ("%", 1), (" ab ", 2), ("rack9", 1), ("AB%1CD", 0), ("A组", 0), ("", 2) })
        {
            _page.Keyword = keyword;
            Assert.True(_page.IsLoading);
            Assert.False(_page.CanExport);
            await _page.Refreshing;
            Assert.Equal((keyword, expected), (keyword, _page.Details.Count));
        }

        var delays = _time.Delays.Count;
        var first = Type("a");
        await Type("ab%");
        await first;
        Assert.Equal((delays + 2, 1), (_time.Delays.Count, _page.Details.Count));
        Assert.All(_time.Delays, delay => Assert.Equal(TimeSpan.FromMilliseconds(250), delay));
        Assert.Single(_store.Queries);

        Task Type(string text) { _page.Keyword = text; return _page.Refreshing; }
    }

    [Fact]
    public async Task SupersededQueries_AreCancelled_AndTheirLateResultsIgnored()
    {
        var errors = new List<Exception>();
        _page.LoadFailed += errors.Add;
        var (slow, failing) = (_store.Hold(), _store.Hold());
        _page.Activate(Project);
        var first = _page.Refreshing;
        await _store.WaitForQueries(1);
        _page.ModeIndex = 1;
        var second = _page.Refreshing;
        await _store.WaitForQueries(2);
        _store.Records = [Record(ProductState.Pass, T0, Context(simulated: true))];
        _page.UsePreset(7);
        await _page.Refreshing;
        Assert.All(_store.Tokens.Take(2), token => Assert.True(token.IsCancellationRequested));

        slow.SetResult([Record(ProductState.Fail, T0), Record(ProductState.Fail, T0)]);
        failing.SetException(new IOException("迟到的错误"));
        await Task.WhenAll(first, second);
        Assert.Equal((1, false, false), (_page.Details.Count, _page.HasFailed, _page.IsLoading));
        Assert.Empty(errors);
    }

    [Fact]
    public async Task LeavingOrDisposing_StopsPendingWork_AndPublishesNothing()
    {
        var held = _store.Hold();
        _page.Activate(Project);
        var pending = _page.Refreshing;
        await _store.WaitForQueries(1);
        _page.Deactivate();
        held.SetResult([Record(ProductState.Pass, T0)]);
        await pending;
        Assert.Equal((null, false), (_page.Report, _page.IsLoading));
        Assert.True(_store.Tokens[0].IsCancellationRequested);

        _page.ModeIndex = 1;
        _page.Dispose();
        _page.Keyword = "x";
        Assert.Single(_store.Queries);
    }

    [Fact]
    public async Task Failure_IsDistinctFromEmpty_AndRecoversOnRefresh()
    {
        _store.Records = [Record(ProductState.Pass, T0)];
        await Open(Project);
        Assert.True(_page.CanExport);

        var errors = new List<Exception>();
        _page.LoadFailed += errors.Add;
        _store.Hold().SetException(new InvalidDataException("坏了"));
        _page.Refresh();
        await _page.Refreshing;
        Assert.Equal(("查询失败", null, false), (_page.Notice, _page.Report, _page.CanExport));
        Assert.IsType<InvalidDataException>(Assert.Single(errors));

        _page.Refresh();
        await _page.Refreshing;
        Assert.Equal(("", true), (_page.Notice, _page.CanExport));
    }

    [Fact]
    public async Task Export_UsesExactlyWhatIsShown()
    {
        _store.Records = [Record(ProductState.Pass, T0, barcodes: ["A"]), Record(ProductState.Fail, T0, barcodes: ["B"])];
        await Open(Project);
        _page.Keyword = "b";
        await _page.Refreshing;
        await _page.ExportAsync(_page.Report!, "x.csv");

        var exported = Assert.Single(_exporter.Reports);
        Assert.Same(_page.Report, exported);
        Assert.Equal(_page.Details.Select(row => row.Record), exported.Records);
        Assert.Equal((_page.Sections.Single().Counts, "b", "产线"), (exported.Summaries.Single().Summary.Counts, exported.Filter.Keyword, exported.ProjectName));
        Assert.Equal("电压过高 13 V，范围 11.4–12.6 V，满载", _page.Details.Single().Reason);
    }

    [Fact]
    public async Task ExportReentrancy_LoadFailedState_DropdownReset_AndMinDate_AreHandledSafely()
    {
        _store.Records = [Record(ProductState.Pass, T0, Context(recipe: "老化A", groupPath: "组A"))];
        await Open(Project);
        Assert.Equal((2, 2), (_page.Recipes.Count, _page.Groups.Count));

        // 导出期间禁止重入且 CanExport 为 false。
        var holdExport = _exporter.Hold();
        var firstExport = _page.ExportAsync(_page.Report!, "a.csv");
        Assert.Equal((true, false, "导出中…"), (_page.IsExporting, _page.CanExport, _page.Status));
        await _page.ExportAsync(_page.Report!, "b.csv");
        Assert.Single(_exporter.Reports);
        holdExport.SetResult();
        await firstExport;
        Assert.Equal((false, true), (_page.IsExporting, _page.CanExport));

        // LoadFailed 回调时 IsLoading 已为 false，且下拉项已清空。
        bool? loadingDuringCallback = null;
        _page.LoadFailed += _ => loadingDuringCallback = _page.IsLoading;
        _store.Hold().SetException(new IOException("读取失败"));
        _page.Refresh();
        await _page.Refreshing;
        Assert.Equal(false, loadingDuringCallback);
        Assert.Equal((1, 1), (_page.Recipes.Count, _page.Groups.Count));

        // 重新加载后切换无项目时重置下拉项。
        _page.Refresh();
        await _page.Refreshing;
        Assert.Equal((2, 2), (_page.Recipes.Count, _page.Groups.Count));
        await Open(null);
        Assert.Equal((1, 1), (_page.Recipes.Count, _page.Groups.Count));

        // 极端边界日期在前端拦截为 DateError，不抛异常。
        _page.ScopeIndex = 1;
        await _page.Refreshing;
        var beforeQueries = _store.Queries.Count;
        _page.FromDate = DateTime.MinValue;
        Assert.Equal((beforeQueries, "日期超出可统计的范围"), (_store.Queries.Count, _page.Notice));
    }

    [Fact]
    public void AnalyticsSection_HandlesEmptyBuckets_AndBarVisibilityMatchesHeights()
    {
        var emptySummary = new ProductionSummary(new(0, 0, 0), null, ProductionGranularity.Day, [], [], [], []);
        var emptySection = AnalyticsSection.From(new(false, emptySummary), withProject: false);
        Assert.Empty(emptySection.Bars);

        var buckets = new ProductionBucket[]
        {
            new(T0, T0.AddHours(1), new(0, 0, 0)),
            new(T0.AddHours(1), T0.AddHours(2), new(5, 0, 0)),
            new(T0.AddHours(2), T0.AddHours(3), new(0, 2, 0))
        };
        var summary = new ProductionSummary(new(5, 2, 0), null, ProductionGranularity.Hour, buckets, [], [], []);
        var section = AnalyticsSection.From(new(false, summary), withProject: false);

        Assert.Equal((false, false), (section.Bars[0].HasPass, section.Bars[0].HasFail));
        Assert.Equal((true, false), (section.Bars[1].HasPass, section.Bars[1].HasFail));
        Assert.Equal((false, true), (section.Bars[2].HasPass, section.Bars[2].HasFail));
    }

    private Task Open(Guid? project)
    {
        _page.Activate(project);
        return _page.Refreshing;
    }

    private static DateTimeOffset Local(int day) => new(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(8));

    private sealed class FakeStore : IProductionRecordStore
    {
        private readonly Queue<TaskCompletionSource<IReadOnlyList<ProductionRecord>>> _held = [];
        private readonly Lock _gate = new();
        public IReadOnlyList<ProductionRecord> Records { get; set; } = [];
        public List<ProductionQueryFilter> Queries { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];

        // 让下一次查询等到手动给出结果，且不理会取消。
        public TaskCompletionSource<IReadOnlyList<ProductionRecord>> Hold()
        {
            var source = new TaskCompletionSource<IReadOnlyList<ProductionRecord>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _held.Enqueue(source);
            return source;
        }

        public Task AppendAsync(ProductionRecord record, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ProductionRecord>> QueryAsync(ProductionQueryFilter filter, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                Queries.Add(filter);
                Tokens.Add(cancellationToken);
                return _held.TryDequeue(out var source) ? source.Task : Task.FromResult(Records);
            }
        }

        public async Task WaitForQueries(int count)
        {
            while (true)
            {
                lock (_gate) if (Queries.Count >= count) return;
                await Task.Delay(5).WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }

    private sealed class FakeExporter : IProductionReportExporter
    {
        private TaskCompletionSource? _held;
        public List<ProductionReport> Reports { get; } = [];

        public TaskCompletionSource Hold() => _held = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ExportAsync(ProductionReport report, string filePath, CancellationToken cancellationToken = default)
        {
            Reports.Add(report);
            var held = Interlocked.Exchange(ref _held, null);
            return held is not null ? held.Task : Task.CompletedTask;
        }
    }

    // 记录防抖时长，并立刻到点。
    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public List<TimeSpan> Delays { get; } = [];
        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Add(dueTime);
            return base.CreateTimer(callback, state, TimeSpan.FromMilliseconds(20), period);
        }
    }
}
