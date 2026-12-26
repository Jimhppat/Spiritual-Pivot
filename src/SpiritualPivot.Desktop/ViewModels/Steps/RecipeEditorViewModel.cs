using System.Globalization;
using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>测试配方编辑页：解耦模块参数包、时序循环树、外部总时长与时间轴。</summary>
public sealed class RecipeEditorViewModel : EditNode
{
    private static readonly IReadOnlyList<string> DefaultDurationUnits =
        [.. StepParameters.DurationUnitChoices.Select(choice => choice.Label)];

    private readonly Func<BurnInRecipe, RecipeDocument> _save;
    private readonly List<ParameterPackItem> _packs = [];
    private readonly ScheduleTreeEdit _schedule = new();
    private readonly Dictionary<Guid, Dictionary<string, StepParamValue>> _stepTimingStore = [];
    private readonly Dictionary<Guid, Dictionary<string, StepParamValue>> _extraStepTimings = [];
    private string? _name, _productName, _totalDurationText;
    private int _totalDurationUnitIndex = 1;
    private Guid? _selectedFlowId;
    private RecipeParameterAnalysis _analysis = null!;

    public RecipeEditorViewModel(
        RecipeDocument document,
        IReadOnlyList<TestFlow> availableFlows,
        Func<BurnInRecipe, RecipeDocument> save)
    {
        (Document, AvailableFlows, _save) = (document, availableFlows, save);
        (_name, _productName, _selectedFlowId) = (document.Recipe.Name, document.Recipe.ProductName, document.Recipe.FlowId);
        FlowChoices = ["未绑定", .. availableFlows.Select(flow => flow.Name)];

        foreach (var pack in document.Recipe.ParameterPacks)
            _packs.Add(new(pack.Id, pack.Name, pack.StepParams, OnPackNameChanged));
        foreach (var (stepId, values) in document.Recipe.StepTimings)
            if (values.Count > 0) _stepTimingStore[stepId] = new Dictionary<string, StepParamValue>(values, StringComparer.Ordinal);
        if (document.Recipe.TotalDuration is { } total)
        {
            _totalDurationText = total.Duration.IsInvalidNumber
                ? total.Duration.Text
                : total.Duration.Number?.ToString("G", CultureInfo.InvariantCulture) ?? total.Duration.Text;
            var idx = StepParameters.DurationUnitChoices.Index().FirstOrDefault(c => c.Item.Code == total.Unit, (-1, null!)).Index;
            if (idx >= 0) _totalDurationUnitIndex = idx;
        }

        _schedule.Load(document.Recipe.Stages, OnScheduleEdited);
        SyncLists();
        SelectPackInternal(_packs.FirstOrDefault());
        RebuildPackEditor();
        RebuildTimingEditor();
        Validate();
        IsDirty = false;
    }

    public RecipeDocument Document { get; private set; }
    public IReadOnlyList<TestFlow> AvailableFlows { get; }
    public IReadOnlyList<string> FlowChoices { get; }
    public TestFlow? SelectedFlow => _selectedFlowId is { } id ? AvailableFlows.FirstOrDefault(flow => flow.Id == id) : null;
    public RecipeEditorTab ActiveTab { get; private set; } = RecipeEditorTab.Parameters;
    public bool IsParametersTab => ActiveTab == RecipeEditorTab.Parameters;
    public bool IsScheduleTab => ActiveTab == RecipeEditorTab.Schedule;
    public IReadOnlyList<ParameterPackItem> ParameterPacks { get; private set; } = [];
    public bool HasParameterPacks => ParameterPacks.Count > 0;
    public ParameterPackItem? SelectedPack { get; private set; }
    public bool HasSelectedPack => SelectedPack is not null;
    public IReadOnlyList<ScheduleNodeEdit> ScheduleRows => _schedule.Rows;
    public bool HasStages => _schedule.Rows.Count > 0;
    public IReadOnlyList<ScheduleNodeEdit> MarkedSchedule => _schedule.Marked;
    public bool HasMarkedSchedule => _schedule.HasMarked;
    public TimingStageEdit? SelectedStage => _schedule.Lead as TimingStageEdit ?? _schedule.Marked.OfType<TimingStageEdit>().FirstOrDefault();
    public bool CanUngroupSchedule => _schedule.CanUngroup;
    public bool CanMoveScheduleUp => _schedule.CanMoveUp;
    public bool CanMoveScheduleDown => _schedule.CanMoveDown;
    public IReadOnlyList<string> TotalDurationUnitLabels => DefaultDurationUnits;
    public string TotalDurationUnitCode => StepParameters.DurationUnitChoices[_totalDurationUnitIndex].Code;
    public string TotalDurationError { get; private set; } = "";
    public bool HasTotalDurationError => TotalDurationError.Length > 0;
    public IReadOnlyList<StepParamCard> StepParamCards { get; private set; } = [];
    public bool HasStepParamCards => StepParamCards.Count > 0;
    public IReadOnlyList<StepParamCard> StepTimingCards { get; private set; } = [];
    public bool HasStepTimingCards => StepTimingCards.Count > 0;
    public IReadOnlyList<FlowPreviewRow> PreviewRows { get; private set; } = [];
    public bool HasPreviewRows => PreviewRows.Count > 0;
    public RecipeTimeline? Timeline { get; private set; }
    public bool HasTimeline => Timeline is { HasContent: true };
    public string TimelineSummary { get; private set; } = "";
    public bool IsFlowMissing => _analysis.IsFlowMissing;
    public bool HasOrphanParams => _analysis.OrphanStepIds.Count > 0;
    public string OrphanNotice => HasOrphanParams ? $"流程步骤已变更，有 {_analysis.OrphanStepIds.Count} 处失效参数" : "";
    public string MissingFlowNotice => IsFlowMissing ? "绑定的测试流程不存在或未能加载，请重新选择" : "";
    public string EmptyParamsMessage => IsFlowMissing ? "绑定的测试流程已缺失，请在顶部重新选择"
        : SelectedFlow is null ? "请先在顶部选择测试流程"
        : SelectedPack is null ? "请先新建或选择一个参数包" : "当前测试流程无可配置的模块参数";
    public bool IsDirty { get; private set; }
    public string Message { get; private set; } = "";
    public string? Name { get => _name; set => SetText(ref _name, value, nameof(Name)); }
    public string? ProductName { get => _productName; set => SetText(ref _productName, value, nameof(ProductName)); }

    public string? TotalDurationText { get => _totalDurationText; set { if (_totalDurationText == value) return; _totalDurationText = value; Notify(nameof(TotalDurationText)); Validate(); MarkDirty(); } }

    public int TotalDurationUnitIndex
    {
        get => _totalDurationUnitIndex;
        set { if (value < 0 || value >= TotalDurationUnitLabels.Count || _totalDurationUnitIndex == value) return; _totalDurationUnitIndex = value; Notify(nameof(TotalDurationUnitIndex), nameof(TotalDurationUnitCode)); Validate(); MarkDirty(); }
    }

    public int SelectedFlowIndex
    {
        get => RecipeScheduleOps.FindFlowIndex(AvailableFlows, _selectedFlowId);
        set { if (value >= 0 && value <= AvailableFlows.Count) SelectFlow(value == 0 ? null : AvailableFlows[value - 1].Id); }
    }

    public void SelectTab(RecipeEditorTab tab) { if (ActiveTab == tab) return; ActiveTab = tab; Notify(nameof(ActiveTab), nameof(IsParametersTab), nameof(IsScheduleTab)); }

    public void SelectFlow(Guid? flowId)
    {
        if (_selectedFlowId == flowId) return;
        _selectedFlowId = flowId;
        RebuildPackEditor();
        RebuildTimingEditor();
        Validate();
        MarkDirty();
        Notify(nameof(SelectedFlow), nameof(SelectedFlowIndex));
    }

    public void SelectPack(ParameterPackItem? pack) { if (ReferenceEquals(SelectedPack, pack)) return; SelectPackInternal(pack); RebuildPackEditor(); Validate(); }
    public ParameterPackItem AddPack() => InsertPack(_packs.Count, new(Guid.CreateVersion7(), RecipeScheduleOps.NextPackName(_packs, "参数"), null, OnPackNameChanged));

    public ParameterPackItem? DuplicatePack() => SelectedPack is { } source
        ? InsertPack(_packs.IndexOf(source) + 1, source.Clone(Guid.CreateVersion7(), RecipeScheduleOps.NextCopyName(_packs, string.IsNullOrWhiteSpace(source.Name) ? "参数" : source.Name.Trim())))
        : null;

    public bool DeletePack()
    {
        if (SelectedPack is not { } target) return false;
        var refs = _schedule.AllStages().Where(stage => stage.PackId == target.Id).Select(stage => stage.StageBadge).ToArray();
        if (refs.Length > 0) { ShowMessage($"参数包“{target.Name}”正被时序 {string.Join("、", refs)} 引用，不能删除"); return false; }
        var idx = _packs.IndexOf(target);
        _packs.RemoveAt(idx);
        SyncLists();
        SelectPackInternal(_packs.Count == 0 ? null : _packs[Math.Min(idx, _packs.Count - 1)]);
        RebuildPackEditor();
        Validate();
        MarkDirty();
        return true;
    }

    public void SelectSchedule(ScheduleNodeEdit item, bool extend = false) { _schedule.Select(item, extend); NotifyScheduleSelection(); }
    public TimingStageEdit AddStage() { var stage = _schedule.AddStage(SelectedPack?.Id ?? _packs.FirstOrDefault()?.Id, OnScheduleEdited); AfterScheduleMutated(); return stage; }
    public TimingLoopEdit? GroupSchedule() { var loop = _schedule.Group(OnScheduleEdited); if (loop is not null) AfterScheduleMutated(); return loop; }
    public void UngroupSchedule() { if (_schedule.Ungroup()) AfterScheduleMutated(); }
    public IReadOnlyList<ScheduleNodeEdit> DuplicateSchedule() { var copies = _schedule.Duplicate(); if (copies.Count > 0) AfterScheduleMutated(); return copies; }
    public void MoveScheduleUp() { if (_schedule.Move(-1)) AfterScheduleMutated(); }
    public void MoveScheduleDown() { if (_schedule.Move(1)) AfterScheduleMutated(); }
    public void DeleteSchedule() { if (_schedule.Delete()) AfterScheduleMutated(); }

    public void ClearOrphanParams()
    {
        if (!HasOrphanParams) return;
        RecipeScheduleOps.RemoveOrphans(_analysis.OrphanStepIds, _packs, _stepTimingStore, _extraStepTimings);
        RebuildPackEditor();
        RebuildTimingEditor();
        Validate();
        MarkDirty();
        ShowMessage("已清理失效参数");
    }

    public bool Check() => TryBuild() is not null;

    public bool Save()
    {
        if (TryBuild() is not { } recipe) return false;
        Document = _save(recipe);
        IsDirty = false;
        Notify(nameof(Document), nameof(IsDirty));
        ShowMessage("已保存");
        return true;
    }

    private ParameterPackItem InsertPack(int index, ParameterPackItem pack)
    {
        _packs.Insert(index, pack);
        SyncLists();
        SelectPackInternal(pack);
        RebuildPackEditor();
        Validate();
        MarkDirty();
        return pack;
    }

    private void AfterScheduleMutated() { SyncLists(); Validate(); MarkDirty(); }

    private BurnInRecipe? TryBuild()
    {
        BurnInRecipe? recipe = null;
        string message;
        try
        {
            (recipe, _) = BuildRecipe(Name ?? "", ProductName ?? "");
            var analysis = RecipeParameterAnalysis.Run(recipe, SelectedFlow);
            message = analysis.Problems.Count > 0 ? $"有 {analysis.Problems.Count} 处问题，没有保存" : "";
        }
        catch (ArgumentException ex) { message = ex.Message.Split(" (Parameter")[0]; }
        ShowMessage(message);
        return message.Length == 0 ? recipe : null;
    }

    private (BurnInRecipe Recipe, Dictionary<RecipeScheduleItem, ScheduleNodeEdit> Sources) BuildRecipe(string name, string productName)
    {
        var (items, sources) = _schedule.Build();
        var recipe = new BurnInRecipe(name, productName)
        {
            FlowId = _selectedFlowId,
            ParameterPacks = [.. _packs.Select(pack => pack.ToModel())],
            StepTimings = RecipeScheduleOps.CopyNonEmpty(_stepTimingStore),
            Stages = items,
            TotalDuration = RecipeScheduleOps.ParseOptionalDuration(_totalDurationText, TotalDurationUnitCode)
        };
        return (recipe, sources);
    }

    private void RebuildPackEditor()
    {
        if (SelectedFlow is not { } flow || SelectedPack is not { } pack)
        {
            StepParamCards = [];
            PreviewRows = [];
            Notify(nameof(StepParamCards), nameof(HasStepParamCards), nameof(PreviewRows), nameof(HasPreviewRows));
            return;
        }
        StepParamCards = FlowPreviewBuilder.BuildModuleCards(flow.Plan, pack.ParamStore, pack.ExtraParams, OnModuleParamEdited);
        PreviewRows = FlowPreviewBuilder.BuildPreviewRows(flow.Plan, pack.ParamStore, _stepTimingStore);
        Notify(nameof(StepParamCards), nameof(HasStepParamCards), nameof(PreviewRows), nameof(HasPreviewRows));
    }

    private void RebuildTimingEditor()
    {
        StepTimingCards = SelectedFlow is { } flow
            ? FlowPreviewBuilder.BuildTimingCards(flow.Plan, _stepTimingStore, _extraStepTimings, OnTimingParamEdited) : [];
        Notify(nameof(StepTimingCards), nameof(HasStepTimingCards));
    }

    private void OnModuleParamEdited(StepParamCard card, StepParamEdit edited)
    {
        if (SelectedPack is not { } pack) return;
        FlowPreviewBuilder.SyncDynamicUnit(card, edited);
        RecipeScheduleOps.SyncCardToStore(pack.ParamStore, pack.ExtraParams, card);
        RecipeScheduleOps.RefreshPreviewRow(PreviewRows, card, pack, _stepTimingStore);
        Validate();
        MarkDirty();
    }

    private void OnTimingParamEdited(StepParamCard card, StepParamEdit edited)
    {
        FlowPreviewBuilder.SyncDynamicUnit(card, edited);
        RecipeScheduleOps.SyncCardToStore(_stepTimingStore, _extraStepTimings, card);
        RecipeScheduleOps.RefreshPreviewRow(PreviewRows, card, SelectedPack, _stepTimingStore);
        Validate();
        MarkDirty();
    }

    private void OnPackNameChanged(ParameterPackItem _) { RecipeScheduleOps.SyncStages(_schedule.AllStages(), _packs); Validate(); MarkDirty(); }
    private void OnScheduleEdited() { Validate(); MarkDirty(); }

    private void Validate()
    {
        var (recipe, sources) = BuildRecipe(string.IsNullOrWhiteSpace(_name) ? "临时" : _name, string.IsNullOrWhiteSpace(_productName) ? "临时" : _productName);
        _analysis = RecipeParameterAnalysis.Run(recipe, SelectedFlow);
        var allStages = _schedule.AllStages();
        TotalDurationError = RecipeScheduleOps.ApplyErrors(_analysis, _packs, SelectedPack, StepParamCards, StepTimingCards, sources, _schedule.Rows, allStages);
        RecipeScheduleOps.UpdateStageSummaries(allStages, _packs, SelectedFlow);

        Timeline = RecipeTimeline.Build(SelectedFlow, recipe.ParameterPacks, recipe.Stages, recipe.StepTimings, recipe.TotalDuration);
        TimelineSummary = FlowPreviewBuilder.FormatScheduleSummary(Timeline);
        Notify(nameof(Timeline), nameof(HasTimeline), nameof(TimelineSummary), nameof(TotalDurationError), nameof(HasTotalDurationError),
            nameof(IsFlowMissing), nameof(HasOrphanParams), nameof(OrphanNotice), nameof(MissingFlowNotice), nameof(EmptyParamsMessage));
    }

    private void SyncLists()
    {
        ParameterPacks = [.. _packs];
        RecipeScheduleOps.SyncStages(_schedule.AllStages(), _packs);
        Notify(nameof(ParameterPacks), nameof(HasParameterPacks), nameof(ScheduleRows), nameof(HasStages));
        NotifyScheduleSelection();
    }

    private void SelectPackInternal(ParameterPackItem? pack) { SelectedPack = pack; foreach (var item in _packs) item.SetSelected(ReferenceEquals(item, pack)); Notify(nameof(SelectedPack), nameof(HasSelectedPack)); }
    private void NotifyScheduleSelection() => Notify(nameof(MarkedSchedule), nameof(HasMarkedSchedule), nameof(SelectedStage), nameof(CanUngroupSchedule), nameof(CanMoveScheduleUp), nameof(CanMoveScheduleDown));
    private void SetText(ref string? target, string? value, string name) { if (target == value) return; target = value; Notify(name); MarkDirty(); }
    private void MarkDirty() { IsDirty = true; Notify(nameof(IsDirty)); ShowMessage(""); }
    private void ShowMessage(string text) { Message = text; Notify(nameof(Message)); }
}
