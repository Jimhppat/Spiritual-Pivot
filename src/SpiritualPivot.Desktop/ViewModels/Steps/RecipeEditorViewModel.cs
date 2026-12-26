using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>测试配方编辑页：解耦模块参数包、串行时序组与实时时间轴。</summary>
public sealed class RecipeEditorViewModel : EditNode
{
    private static readonly IReadOnlyList<string> DefaultDurationUnits =
        [.. StepParameters.DurationUnitChoices.Select(choice => choice.Label)];

    private readonly Func<BurnInRecipe, RecipeDocument> _save;
    private readonly List<ParameterPackItem> _packs = [];
    private readonly List<ScheduleGroupItem> _groups = [];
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
        foreach (var group in document.Recipe.ScheduleGroups)
            _groups.Add(ScheduleGroupItem.FromModel(group, OnScheduleEdited));
        (_totalDurationText, _totalDurationUnitIndex) = RecipeScheduleOps.ReadDurationFields(document.Recipe.TotalDuration);

        SyncLists();
        SelectPackInternal(_packs.FirstOrDefault());
        SelectGroupInternal(_groups.FirstOrDefault());
        RebuildPackEditor();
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
    public IReadOnlyList<ScheduleGroupItem> ScheduleGroups { get; private set; } = [];
    public bool HasScheduleGroups => ScheduleGroups.Count > 0;
    public ScheduleGroupItem? SelectedGroup { get; private set; }
    public bool HasSelectedGroup => SelectedGroup is not null;
    public bool CanMoveGroupUp => SelectedGroup is not null && _groups.IndexOf(SelectedGroup) > 0;
    public bool CanMoveGroupDown => SelectedGroup is not null && _groups.IndexOf(SelectedGroup) is >= 0 and var i && i < _groups.Count - 1;
    public IReadOnlyList<ScheduleNodeEdit> ScheduleRows => SelectedGroup?.Tree.Rows ?? [];
    public bool HasStages => ScheduleRows.Count > 0;
    public IReadOnlyList<ScheduleNodeEdit> MarkedSchedule => SelectedGroup?.Tree.Marked ?? [];
    public bool HasMarkedSchedule => SelectedGroup?.Tree.HasMarked == true;
    public TimingStageEdit? SelectedStage => SelectedGroup?.Tree.Lead as TimingStageEdit ?? MarkedSchedule.OfType<TimingStageEdit>().FirstOrDefault();
    public bool CanUngroupSchedule => SelectedGroup?.Tree.CanUngroup == true;
    public bool CanMoveScheduleUp => SelectedGroup?.Tree.CanMoveUp == true;
    public bool CanMoveScheduleDown => SelectedGroup?.Tree.CanMoveDown == true;
    public IReadOnlyList<string> TotalDurationUnitLabels => DefaultDurationUnits;
    public string TotalDurationUnitCode => StepParameters.DurationUnitChoices[_totalDurationUnitIndex].Code;
    public string TotalDurationError { get; private set; } = "";
    public bool HasTotalDurationError => TotalDurationError.Length > 0;
    public IReadOnlyList<StepParamCard> StepParamCards { get; private set; } = [];
    public bool HasStepParamCards => StepParamCards.Count > 0;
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
    public string EmptyScheduleMessage => SelectedGroup is null ? "请先新建或选择一个时序组" : "暂无时序阶段";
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
        Validate();
        MarkDirty();
        Notify(nameof(SelectedFlow), nameof(SelectedFlowIndex));
    }

    public void SelectPack(ParameterPackItem? pack) { if (ReferenceEquals(SelectedPack, pack)) return; SelectPackInternal(pack); RebuildPackEditor(); Validate(); }
    public ParameterPackItem AddPack() => InsertPack(_packs.Count, new(Guid.CreateVersion7(), RecipeScheduleOps.NextUniqueName(_packs.Select(p => p.Name), "参数"), null, OnPackNameChanged));

    public ParameterPackItem? DuplicatePack() => SelectedPack is { } source
        ? InsertPack(_packs.IndexOf(source) + 1, source.Clone(Guid.CreateVersion7(), RecipeScheduleOps.NextCopyName(_packs.Select(p => p.Name), string.IsNullOrWhiteSpace(source.Name) ? "参数" : source.Name.Trim())))
        : null;

    public bool DeletePack()
    {
        if (SelectedPack is not { } target) return false;
        var refs = _groups.SelectMany(g => g.Tree.AllStages().Where(s => s.PackId == target.Id).Select(s => $"{g.Name} {s.StageBadge}")).ToArray();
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

    public void SelectGroup(ScheduleGroupItem? group) { if (ReferenceEquals(SelectedGroup, group)) return; SelectGroupInternal(group); NotifyScheduleTree(); }
    public ScheduleGroupItem AddGroup() => InsertGroup(_groups.Count, new(Guid.CreateVersion7(), RecipeScheduleOps.NextUniqueName(_groups.Select(g => g.Name), "时序组 "), OnScheduleEdited));

    public ScheduleGroupItem? DuplicateGroup() => SelectedGroup is { } source
        ? InsertGroup(_groups.IndexOf(source) + 1, source.Clone(Guid.CreateVersion7(), RecipeScheduleOps.NextCopyName(_groups.Select(g => g.Name), string.IsNullOrWhiteSpace(source.Name) ? "时序组" : source.Name.Trim())))
        : null;

    public void MoveGroupUp() => MoveGroup(-1);
    public void MoveGroupDown() => MoveGroup(1);

    public void DeleteGroup()
    {
        if (SelectedGroup is not { } target) return;
        var idx = _groups.IndexOf(target);
        _groups.RemoveAt(idx);
        SelectGroupInternal(_groups.Count == 0 ? null : _groups[Math.Min(idx, _groups.Count - 1)]);
        SyncLists();
        Validate();
        MarkDirty();
    }

    public void SelectSchedule(ScheduleNodeEdit item, bool extend = false) { SelectedGroup?.Tree.Select(item, extend); NotifyScheduleSelection(); }

    public TimingStageEdit AddStage()
    {
        var group = SelectedGroup ?? AddGroup();
        var stage = group.Tree.AddStage(SelectedPack?.Id ?? _packs.FirstOrDefault()?.Id, OnScheduleEdited);
        AfterScheduleMutated();
        return stage;
    }

    public TimingLoopEdit? GroupSchedule() { var loop = SelectedGroup?.Tree.Group(OnScheduleEdited); if (loop is not null) AfterScheduleMutated(); return loop; }
    public void UngroupSchedule() { if (SelectedGroup?.Tree.Ungroup() == true) AfterScheduleMutated(); }
    public IReadOnlyList<ScheduleNodeEdit> DuplicateSchedule() { var copies = SelectedGroup?.Tree.Duplicate() ?? []; if (copies.Count > 0) AfterScheduleMutated(); return copies; }
    public void MoveScheduleUp() { if (SelectedGroup?.Tree.Move(-1) == true) AfterScheduleMutated(); }
    public void MoveScheduleDown() { if (SelectedGroup?.Tree.Move(1) == true) AfterScheduleMutated(); }
    public void DeleteSchedule() { if (SelectedGroup?.Tree.Delete() == true) AfterScheduleMutated(); }

    public void ClearOrphanParams()
    {
        if (!HasOrphanParams) return;
        RecipeScheduleOps.RemoveOrphans(_analysis.OrphanStepIds, _packs);
        RebuildPackEditor();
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

    private ParameterPackItem InsertPack(int index, ParameterPackItem pack) { _packs.Insert(index, pack); SyncLists(); SelectPackInternal(pack); RebuildPackEditor(); Validate(); MarkDirty(); return pack; }
    private ScheduleGroupItem InsertGroup(int index, ScheduleGroupItem group) { _groups.Insert(index, group); SelectGroupInternal(group); SyncLists(); Validate(); MarkDirty(); return group; }

    private void MoveGroup(int delta)
    {
        if (SelectedGroup is not { } current) return;
        var (idx, next) = (_groups.IndexOf(current), _groups.IndexOf(current) + delta);
        if (idx < 0 || next < 0 || next >= _groups.Count) return;
        (_groups[idx], _groups[next]) = (_groups[next], _groups[idx]);
        SyncLists();
        Validate();
        MarkDirty();
    }

    private void AfterScheduleMutated() { SyncLists(); Validate(); MarkDirty(); }

    private BurnInRecipe? TryBuild()
    {
        BurnInRecipe? recipe = null;
        string message;
        try { (recipe, _) = BuildRecipe(Name ?? "", ProductName ?? ""); var a = RecipeParameterAnalysis.Run(recipe, SelectedFlow); message = a.Problems.Count > 0 ? $"有 {a.Problems.Count} 处问题，没有保存" : ""; }
        catch (ArgumentException ex) { message = ex.Message.Split(" (Parameter")[0]; }
        ShowMessage(message);
        return message.Length == 0 ? recipe : null;
    }

    private (BurnInRecipe Recipe, Dictionary<RecipeScheduleItem, ScheduleNodeEdit> Sources) BuildRecipe(string name, string productName)
    {
        var (builtGroups, allSources) = RecipeScheduleOps.BuildGroups(_groups);
        var recipe = new BurnInRecipe(name, productName)
        {
            FlowId = _selectedFlowId,
            ParameterPacks = [.. _packs.Select(pack => pack.ToModel())],
            ScheduleGroups = builtGroups,
            TotalDuration = RecipeScheduleOps.ParseOptionalDuration(_totalDurationText, TotalDurationUnitCode)
        };
        return (recipe, allSources);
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
        PreviewRows = FlowPreviewBuilder.BuildPreviewRows(flow.Plan, pack.ParamStore);
        Notify(nameof(StepParamCards), nameof(HasStepParamCards), nameof(PreviewRows), nameof(HasPreviewRows));
    }

    private void OnModuleParamEdited(StepParamCard card, StepParamEdit edited)
    {
        if (SelectedPack is not { } pack) return;
        FlowPreviewBuilder.SyncDynamicUnit(card, edited);
        RecipeScheduleOps.SyncCardToStore(pack.ParamStore, pack.ExtraParams, card);
        RecipeScheduleOps.RefreshPreviewRow(PreviewRows, card, pack);
        Validate();
        MarkDirty();
    }

    private void OnPackNameChanged(ParameterPackItem _) { RecipeScheduleOps.SyncAllGroups(_groups, _packs, SelectedFlow); Validate(); MarkDirty(); }
    private void OnScheduleEdited() { Validate(); MarkDirty(); }

    private void Validate()
    {
        var (recipe, sources) = BuildRecipe(string.IsNullOrWhiteSpace(_name) ? "临时" : _name, string.IsNullOrWhiteSpace(_productName) ? "临时" : _productName);
        _analysis = RecipeParameterAnalysis.Run(recipe, SelectedFlow);
        TotalDurationError = RecipeScheduleOps.ApplyErrors(_analysis, _packs, SelectedPack, StepParamCards, _groups, sources);
        RecipeScheduleOps.SyncAllGroups(_groups, _packs, SelectedFlow);

        Timeline = RecipeTimeline.Build(SelectedFlow, recipe.ParameterPacks, recipe.ScheduleGroups, recipe.TotalDuration);
        TimelineSummary = FlowPreviewBuilder.FormatScheduleSummary(Timeline);
        RecipeScheduleOps.UpdateGroupBadges(_groups, Timeline);
        Notify(nameof(Timeline), nameof(HasTimeline), nameof(TimelineSummary), nameof(TotalDurationError), nameof(HasTotalDurationError),
            nameof(IsFlowMissing), nameof(HasOrphanParams), nameof(OrphanNotice), nameof(MissingFlowNotice), nameof(EmptyParamsMessage), nameof(EmptyScheduleMessage));
    }

    private void SyncLists()
    {
        ParameterPacks = [.. _packs];
        ScheduleGroups = [.. _groups];
        RecipeScheduleOps.SyncAllGroups(_groups, _packs, SelectedFlow);
        Notify(nameof(ParameterPacks), nameof(HasParameterPacks), nameof(ScheduleGroups), nameof(HasScheduleGroups), nameof(CanMoveGroupUp), nameof(CanMoveGroupDown));
        NotifyScheduleTree();
    }

    private void SelectPackInternal(ParameterPackItem? pack) { SelectedPack = pack; foreach (var item in _packs) item.SetSelected(ReferenceEquals(item, pack)); Notify(nameof(SelectedPack), nameof(HasSelectedPack)); }
    private void SelectGroupInternal(ScheduleGroupItem? group) { SelectedGroup = group; foreach (var item in _groups) item.SetSelected(ReferenceEquals(item, group)); Notify(nameof(SelectedGroup), nameof(HasSelectedGroup), nameof(CanMoveGroupUp), nameof(CanMoveGroupDown), nameof(EmptyScheduleMessage)); }
    private void NotifyScheduleTree() { Notify(nameof(ScheduleRows), nameof(HasStages)); NotifyScheduleSelection(); }
    private void NotifyScheduleSelection() => Notify(nameof(MarkedSchedule), nameof(HasMarkedSchedule), nameof(SelectedStage), nameof(CanUngroupSchedule), nameof(CanMoveScheduleUp), nameof(CanMoveScheduleDown));
    private void SetText(ref string? target, string? value, string name) { if (target == value) return; target = value; Notify(name); MarkDirty(); }
    private void MarkDirty() { IsDirty = true; Notify(nameof(IsDirty)); ShowMessage(""); }
    private void ShowMessage(string text) { Message = text; Notify(nameof(Message)); }
}
