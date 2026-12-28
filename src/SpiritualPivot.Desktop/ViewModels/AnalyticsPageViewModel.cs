using System.ComponentModel;
using SpiritualPivot.Application.Analytics;
using SpiritualPivot.Kernel.Analytics;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>产能分析页，读出记录后在内存里筛选统计。</summary>
public sealed class AnalyticsPageViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly TimeSpan TypingDelay = TimeSpan.FromMilliseconds(250);
    private static readonly AnalyticsRecipeChoice AllRecipes = new(null, "全部");
    private static readonly AnalyticsGroupChoice AllGroups = new(null, "全部");
    private readonly IProductionRecordStore _store;
    private readonly IProductionReportExporter _exporter;
    private readonly TimeProvider _time;
    private readonly TimeZoneInfo _timeZone;
    private IReadOnlyList<ProductionRecord>? _loaded;
    private CancellationTokenSource? _work;
    private CancellationTokenSource? _export;
    private Guid? _projectId;
    private int? _presetDays = 1;
    private DateTime? _from;
    private DateTime? _to;
    private AnalyticsRecipeChoice _recipe = AllRecipes;
    private AnalyticsGroupChoice _group = AllGroups;
    private bool _active;

    public AnalyticsPageViewModel(
        IProductionRecordStore store, IProductionReportExporter exporter, TimeZoneInfo? timeZone = null, TimeProvider? timeProvider = null)
    {
        (_store, _exporter, _time) = (store, exporter, timeProvider ?? TimeProvider.System);
        _timeZone = timeZone ?? _time.LocalTimeZone;
        ApplyPreset();
    }

    /// <summary>查询或统计失败时通知页面提示。</summary>
    internal event Action<Exception>? LoadFailed;

    /// <summary>最近一次刷新，被取代时也会结束。</summary>
    internal Task Refreshing { get; private set; } = Task.CompletedTask;

    public ProductionReport? Report { get; private set; }
    public IReadOnlyList<AnalyticsSection> Sections { get; private set; } = [];
    public IReadOnlyList<AnalyticsDetail> Details { get; private set; } = [];
    public IReadOnlyList<AnalyticsRecipeChoice> Recipes { get; private set; } = [AllRecipes];
    public IReadOnlyList<AnalyticsGroupChoice> Groups { get; private set; } = [AllGroups];

    public bool IsLoading => _work is not null;
    public bool IsExporting => _export is not null;
    public bool HasFailed { get; private set; }
    public bool HasReport => Report is not null;
    public bool HasDetails => Details.Count > 0;
    public bool CanExport => HasDetails && !IsLoading && !IsExporting && !HasFailed;
    public bool HasNotice => Notice.Length > 0;
    public string Status => IsExporting ? "导出中…" : IsLoading ? "查询中…" : HasReport ? $"{Details.Count} 条" : "";
    public string Notice => IsLoading ? ""
        : NeedsProject ? "未打开项目"
        : DateError ?? (HasFailed ? "查询失败" : HasReport && !HasDetails ? "暂无记录" : "");

    public bool IsToday => _presetDays == 1;
    public bool IsLast7Days => _presetDays == 7;
    public bool IsLast30Days => _presetDays == 30;

    public DateTime? FromDate
    {
        get => _from;
        set
        {
            var normalized = value?.Date;
            if (_from != normalized) { _from = normalized; UseCustomDates(); }
        }
    }

    public DateTime? ToDate
    {
        get => _to;
        set
        {
            var normalized = value?.Date;
            if (_to != normalized) { _to = normalized; UseCustomDates(); }
        }
    }

    // 0 为当前项目，1 为全部项目。
    public int ScopeIndex { get; set { if (field != value) { field = value; Restart(reload: true); } } }

    // 0 为实机，1 为仿真，2 为两者分开统计。
    public int ModeIndex { get; set { if (field != value) { field = value; Restart(reload: true); } } }

    // 选项更新时下拉框会短暂写回空值，忽略即可。
    public AnalyticsRecipeChoice? SelectedRecipe
    {
        get => _recipe;
        set { if (value is not null && _recipe != value) { _recipe = value; Restart(reload: false); } }
    }

    public AnalyticsGroupChoice? SelectedGroup
    {
        get => _group;
        set { if (value is not null && _group != value) { _group = value; Restart(reload: false); } }
    }

    public string? Keyword { get; set { if (field != value) { field = value; Restart(reload: false, TypingDelay); } } }

    private bool NeedsProject => ScopeIndex == 0 && _projectId is null;

    private string? DateError => (_from, _to) switch
    {
        (null, _) or (_, null) => "请选择日期",
        var (from, to) when from > to => "开始日期不能晚于结束日期",
        var (from, to) when DateOnly.FromDateTime(from.Value) == DateOnly.MinValue
            || DateOnly.FromDateTime(to.Value) >= DateOnly.MaxValue.AddDays(-1) => "日期超出可统计的范围",
        _ => null
    };

    /// <summary>进入页面或换项目时重新读取，自定义日期不变。</summary>
    internal void Activate(Guid? projectId)
    {
        (_projectId, _active) = (projectId, true);
        Refresh();
    }

    /// <summary>离开页面时停止未完成的查询。</summary>
    internal void Deactivate()
    {
        _active = false;
        Cancel();
    }

    internal void Refresh()
    {
        ApplyPreset();
        Restart(reload: true);
    }

    internal void UsePreset(int days)
    {
        _presetDays = days;
        Refresh();
    }

    internal async Task ExportAsync(ProductionReport report, string path)
    {
        if (IsExporting) return;
        var cts = _export = new CancellationTokenSource();
        NotifyState();
        try { await _exporter.ExportAsync(report, path, cts.Token); }
        finally
        {
            if (ReferenceEquals(_export, cts)) _export = null;
            cts.Dispose();
            NotifyState();
        }
    }

    public void Dispose()
    {
        Deactivate();
        _export?.Cancel();
        _export = null;
        LoadFailed = null;
    }

    private void ApplyPreset()
    {
        if (_presetDays is not { } days) return;
        var today = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _timeZone).Date;
        (_from, _to) = (today.AddDays(1 - days), today);
        NotifyDates();
    }

    private void UseCustomDates()
    {
        _presetDays = null;
        NotifyDates();
        Restart(reload: true);
    }

    private void Cancel()
    {
        _work?.Cancel();
        _work = null;
    }

    private void Restart(bool reload, TimeSpan delay = default)
    {
        Cancel();
        if (reload) _loaded = null;
        if (!_active) return;
        HasFailed = false;
        if (NeedsProject || DateError is not null)
        {
            if (NeedsProject) ResetChoices();
            Publish(null, [], []);
        }
        else Refreshing = RunAsync(delay);
    }

    private async Task RunAsync(TimeSpan delay)
    {
        var work = _work = new CancellationTokenSource();
        NotifyState();
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, _time, work.Token);
            if (_loaded is null && !await LoadAsync(work)) return;

            var (filter, loaded) = (CreateFilter(), _loaded!);
            var (report, sections, details) = await Task.Run(() =>
            {
                var created = ProductionReport.Create(filter, loaded, _timeZone);
                return (created, created.Summaries.Select(mode => AnalyticsSection.From(mode, filter.ProjectId is null)).ToArray(),
                    created.Records.Select(record => new AnalyticsDetail(record, _timeZone)).ToArray());
            }, work.Token);
            if (_work == work)
            {
                _work = null;
                Publish(report, sections, details);
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            // 条件又变了或已离开，由新的刷新负责显示。
        }
        catch (Exception ex)
        {
            if (_work != work) return;
            _work = null;
            (_loaded, HasFailed) = (null, true);
            ResetChoices();
            Publish(null, [], []);
            LoadFailed?.Invoke(ex);
        }
        finally
        {
            if (_work == work) _work = null;
            work.Dispose();
            NotifyState();
        }
    }

    /// <summary>读出记录并更新选项，已被取代时返回否。</summary>
    private async Task<bool> LoadAsync(CancellationTokenSource work)
    {
        var filter = CreateFilter();
        var allProjects = filter.ProjectId is null;
        var (loaded, recipes, groups) = await Task.Run(async () =>
        {
            var (from, to) = ProductionAnalytics.GetRange(filter.FromDate, filter.ToDate, _timeZone);
            var records = await _store.QueryAsync(new(filter.ProjectId, from, to, filter.IsSimulated), work.Token);
            return (records,
                ProductionAnalytics.ListRecipes(records).Select(recipe => new AnalyticsRecipeChoice(recipe, ProductionText.RecipeOf(recipe))).ToArray(),
                ProductionAnalytics.ListGroups(records).Select(group => new AnalyticsGroupChoice(group, ProductionText.GroupOf(group, allProjects))).ToArray());
        }, work.Token);
        if (_work != work) return false;

        _loaded = loaded;
        ShowChoices([AllRecipes, .. recipes], [AllGroups, .. groups]);
        return true;
    }

    private void ResetChoices() => ShowChoices([AllRecipes], [AllGroups]);

    // 原来选中的仍存在就保留，否则回到全部。
    private void ShowChoices(AnalyticsRecipeChoice[] recipes, AnalyticsGroupChoice[] groups)
    {
        _recipe = recipes.FirstOrDefault(item => item.Recipe == _recipe.Recipe) ?? AllRecipes;
        _group = groups.FirstOrDefault(item => item.Group?.Key == _group.Group?.Key) ?? AllGroups;
        if (!Recipes.SequenceEqual(recipes)) { Recipes = recipes; Notify(nameof(Recipes)); }
        if (!Groups.SequenceEqual(groups)) { Groups = groups; Notify(nameof(Groups)); }
        Notify(nameof(SelectedRecipe), nameof(SelectedGroup));
    }

    private ProductionReportFilter CreateFilter() => new(
        DateOnly.FromDateTime(_from!.Value), DateOnly.FromDateTime(_to!.Value), ScopeIndex == 0 ? _projectId : null,
        ModeIndex == 2 ? null : ModeIndex == 1, _recipe.Recipe, _group.Group, Keyword);

    private void Publish(ProductionReport? report, IReadOnlyList<AnalyticsSection> sections, IReadOnlyList<AnalyticsDetail> details)
    {
        (Report, Sections, Details) = (report, sections, details);
        Notify(nameof(Report), nameof(Sections), nameof(Details), nameof(HasReport), nameof(HasDetails));
        NotifyState();
    }

    private void NotifyDates() =>
        Notify(nameof(FromDate), nameof(ToDate), nameof(IsToday), nameof(IsLast7Days), nameof(IsLast30Days));

    private void NotifyState() =>
        Notify(nameof(IsLoading), nameof(IsExporting), nameof(HasFailed), nameof(CanExport), nameof(Status), nameof(Notice), nameof(HasNotice));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var property in properties) PropertyChanged?.Invoke(this, new(property));
    }
}
