using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>测试配方编辑页：解耦模块参数包、时间配置与实时时间轴。</summary>
public sealed class RecipeEditorViewModel : EditNode
{
    private readonly Func<BurnInRecipe, RecipeDocument> _save;
    private readonly List<ParameterPackItem> _packs = [];
    private readonly List<TimingStageEdit> _stages = [];
    private readonly Dictionary<Guid, Dictionary<string, StepParamValue>> _stepTimingStore = [];
    private readonly Dictionary<Guid, Dictionary<string, StepParamValue>> _extraStepTimings = [];
    private string? _name, _productName;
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
        foreach (var stage in document.Recipe.Stages)
            _stages.Add(TimingStageEdit.FromModel(stage, OnStageEdited));

        SyncLists();
        SelectPackInternal(_packs.FirstOrDefault());
        SelectStageInternal(_stages.FirstOrDefault());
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
    public IReadOnlyList<TimingStageEdit> Stages { get; private set; } = [];
    public bool HasStages => Stages.Count > 0;
    public TimingStageEdit? SelectedStage { get; private set; }
    public bool HasSelectedStage => SelectedStage is not null;
    public bool CanMoveStageUp => SelectedStage is not null && _stages.IndexOf(SelectedStage) > 0;
    public bool CanMoveStageDown => SelectedStage is not null && _stages.IndexOf(SelectedStage) is >= 0 and var idx && idx < _stages.Count - 1;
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
        var refs = _stages.Where(stage => stage.PackId == target.Id).Select(stage => stage.StageBadge).ToArray();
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

    public void SelectStage(TimingStageEdit? stage) { if (!ReferenceEquals(SelectedStage, stage)) SelectStageInternal(stage); }
    public TimingStageEdit AddStage() => InsertStage(_stages.Count, new(SelectedPack?.Id ?? _packs.FirstOrDefault()?.Id, "", "min", OnStageEdited));
    public TimingStageEdit? DuplicateStage() => SelectedStage is { } source ? InsertStage(_stages.IndexOf(source) + 1, source.Clone()) : null;
    public void MoveStageUp() => MoveStage(-1);
    public void MoveStageDown() => MoveStage(1);

    public void DeleteStage()
    {
        if (SelectedStage is not { } target) return;
        var idx = _stages.IndexOf(target);
        _stages.RemoveAt(idx);
        SyncLists();
        SelectStageInternal(_stages.Count == 0 ? null : _stages[Math.Min(idx, _stages.Count - 1)]);
        Validate();
        MarkDirty();
    }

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

    private TimingStageEdit InsertStage(int index, TimingStageEdit stage)
    {
        _stages.Insert(index, stage);
        SyncLists();
        SelectStageInternal(stage);
        Validate();
        MarkDirty();
        return stage;
    }

    private void MoveStage(int delta)
    {
        if (SelectedStage is not { } current) return;
        var (idx, next) = (_stages.IndexOf(current), _stages.IndexOf(current) + delta);
        if (idx < 0 || next < 0 || next >= _stages.Count) return;
        (_stages[idx], _stages[next]) = (_stages[next], _stages[idx]);
        SyncLists();
        NotifyStageSelection();
        Validate();
        MarkDirty();
    }

    private BurnInRecipe? TryBuild()
    {
        BurnInRecipe? recipe = null;
        string message;
        try
        {
            recipe = BuildRecipe(Name ?? "", ProductName ?? "");
            var analysis = RecipeParameterAnalysis.Run(recipe, SelectedFlow);
            message = analysis.Problems.Count > 0 ? $"有 {analysis.Problems.Count} 处问题，没有保存" : "";
        }
        catch (ArgumentException ex) { message = ex.Message.Split(" (Parameter")[0]; }
        ShowMessage(message);
        return message.Length == 0 ? recipe : null;
    }

    private BurnInRecipe BuildRecipe(string name, string productName) => new(name, productName)
    {
        FlowId = _selectedFlowId,
        ParameterPacks = [.. _packs.Select(pack => pack.ToModel())],
        StepTimings = RecipeScheduleOps.CopyNonEmpty(_stepTimingStore),
        Stages = [.. _stages.Select(stage => stage.ToModel())]
    };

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
            ? FlowPreviewBuilder.BuildTimingCards(flow.Plan, _stepTimingStore, _extraStepTimings, OnTimingParamEdited)
            : [];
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

    private void OnPackNameChanged(ParameterPackItem _) { foreach (var stage in _stages) stage.SyncPacks(_packs); Validate(); MarkDirty(); }
    private void OnStageEdited() { Validate(); MarkDirty(); }

    private void Validate()
    {
        var recipe = BuildRecipe(string.IsNullOrWhiteSpace(_name) ? "临时" : _name, string.IsNullOrWhiteSpace(_productName) ? "临时" : _productName);
        _analysis = RecipeParameterAnalysis.Run(recipe, SelectedFlow);
        RecipeScheduleOps.ApplyErrors(_analysis, _packs, SelectedPack, StepParamCards, StepTimingCards, _stages);

        Timeline = RecipeTimeline.Build(SelectedFlow, recipe.ParameterPacks, recipe.Stages, recipe.StepTimings);
        TimelineSummary = FlowPreviewBuilder.FormatScheduleSummary(Timeline);
        for (var i = 0; i < _stages.Count && i < Timeline.Stages.Count; i++)
            _stages[i].SetSummary(RecipeScheduleOps.FormatStageSummary(Timeline.Stages[i]));

        Notify(nameof(Timeline), nameof(HasTimeline), nameof(TimelineSummary),
            nameof(IsFlowMissing), nameof(HasOrphanParams), nameof(OrphanNotice), nameof(MissingFlowNotice), nameof(EmptyParamsMessage));
    }

    private void SyncLists()
    {
        ParameterPacks = [.. _packs];
        RecipeScheduleOps.SyncStages(_stages, _packs);
        Stages = [.. _stages];
        Notify(nameof(ParameterPacks), nameof(HasParameterPacks), nameof(Stages), nameof(HasStages));
    }

    private void SelectPackInternal(ParameterPackItem? pack) { SelectedPack = pack; foreach (var item in _packs) item.SetSelected(ReferenceEquals(item, pack)); Notify(nameof(SelectedPack), nameof(HasSelectedPack)); }
    private void SelectStageInternal(TimingStageEdit? stage) { SelectedStage = stage; foreach (var item in _stages) item.SetSelected(ReferenceEquals(item, stage)); NotifyStageSelection(); }
    private void NotifyStageSelection() => Notify(nameof(SelectedStage), nameof(HasSelectedStage), nameof(CanMoveStageUp), nameof(CanMoveStageDown));
    private void SetText(ref string? target, string? value, string name) { if (target == value) return; target = value; Notify(name); MarkDirty(); }
    private void MarkDirty() { IsDirty = true; Notify(nameof(IsDirty)); ShowMessage(""); }
    private void ShowMessage(string text) { Message = text; Notify(nameof(Message)); }
}
