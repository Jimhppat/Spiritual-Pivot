using System.Globalization;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>测试配方编辑页的两个解耦工作区标签。</summary>
public enum RecipeEditorTab { Parameters, Schedule }

/// <summary>参数编辑器中的命名模块参数包编辑项。</summary>
public sealed class ParameterPackItem : EditNode
{
    private readonly Action<ParameterPackItem> _onNameChanged;
    private string _name;

    internal ParameterPackItem(
        Guid id,
        string name,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>? stepParams,
        Action<ParameterPackItem> onNameChanged)
    {
        (Id, _name, _onNameChanged) = (id, name, onNameChanged);
        if (stepParams is null) return;
        foreach (var (stepId, values) in stepParams)
            if (values.Count > 0) ParamStore[stepId] = new Dictionary<string, StepParamValue>(values, StringComparer.Ordinal);
    }

    public Guid Id { get; }
    public string Error { get; private set; } = "";
    public bool HasError => Error.Length > 0;
    public int StageRefCount { get; private set; }
    public bool HasStageRefs => StageRefCount > 0;
    public string StageRefBadge => StageRefCount > 0 ? $"{StageRefCount} 段引用" : "";
    public bool IsSelected { get; private set; }

    internal Dictionary<Guid, Dictionary<string, StepParamValue>> ParamStore { get; } = [];
    internal Dictionary<Guid, Dictionary<string, StepParamValue>> ExtraParams { get; } = [];

    public string Name
    {
        get => _name;
        set
        {
            var next = value ?? "";
            if (_name == next) return;
            _name = next;
            Notify(nameof(Name));
            _onNameChanged(this);
        }
    }

    internal void SetError(string error) { if (Error == error) return; Error = error; Notify(nameof(Error), nameof(HasError)); }

    internal void SetStageRefCount(int count)
    {
        if (StageRefCount == count) return;
        StageRefCount = count;
        Notify(nameof(StageRefCount), nameof(HasStageRefs), nameof(StageRefBadge));
    }

    internal void SetSelected(bool selected) { if (IsSelected == selected) return; IsSelected = selected; Notify(nameof(IsSelected)); }

    internal RecipeParameterPack ToModel() => new(Id, _name, RecipeScheduleOps.CopyNonEmpty(ParamStore));

    internal ParameterPackItem Clone(Guid newId, string newName)
    {
        var copy = new ParameterPackItem(newId, newName, null, _onNameChanged);
        foreach (var (stepId, values) in ParamStore)
            copy.ParamStore[stepId] = new Dictionary<string, StepParamValue>(values, StringComparer.Ordinal);
        foreach (var (stepId, values) in ExtraParams)
            copy.ExtraParams[stepId] = new Dictionary<string, StepParamValue>(values, StringComparer.Ordinal);
        return copy;
    }
}

/// <summary>时序编辑器中的单个运行阶段：绑定参数包、时长与单段循环次数。</summary>
public sealed class TimingStageEdit : ScheduleNodeEdit
{
    private static readonly IReadOnlyList<string> DefaultUnitLabels =
        [.. StepParameters.DurationUnitChoices.Select(choice => choice.Label)];

    private readonly Action _onEdited;
    private IReadOnlyList<ParameterPackItem> _packs = [];
    private int _selectedPackIndex = -1;
    private string? _durationText;
    private string? _repeatText;
    private int _unitIndex = 1;
    private bool _syncing;

    internal TimingStageEdit(Guid? packId, string? durationText, string unitCode, string? repeatText, Action onEdited)
    {
        (PackId, _durationText, _repeatText, _onEdited) = (packId, durationText, repeatText, onEdited);
        var idx = StepParameters.DurationUnitChoices.Index()
            .FirstOrDefault(item => item.Item.Code == unitCode, (-1, null!)).Index;
        _unitIndex = idx >= 0 ? idx : 1;
    }

    public int Index { get; private set; }
    public string StageBadge => $"#{Index}";
    public Guid? PackId { get; private set; }
    public IReadOnlyList<string> PackNames { get; private set; } = [];
    public IReadOnlyList<string> UnitLabels => DefaultUnitLabels;
    public string UnitCode => StepParameters.DurationUnitChoices[_unitIndex].Code;
    public string Summary { get; private set; } = "";

    /// <summary>刷新下拉列表时界面会短暂写入 -1，忽略。</summary>
    public int SelectedPackIndex
    {
        get => _selectedPackIndex;
        set
        {
            if (_syncing || value < 0 || value >= _packs.Count || _selectedPackIndex == value) return;
            _selectedPackIndex = value;
            PackId = _packs[value].Id;
            Notify(nameof(SelectedPackIndex), nameof(PackId));
            _onEdited();
        }
    }

    public string? DurationText
    {
        get => _durationText;
        set { if (_durationText == value) return; _durationText = value; Notify(nameof(DurationText)); _onEdited(); }
    }

    public int UnitIndex
    {
        get => _unitIndex;
        set
        {
            if (value < 0 || value >= UnitLabels.Count || _unitIndex == value) return;
            _unitIndex = value;
            Notify(nameof(UnitIndex), nameof(UnitCode));
            _onEdited();
        }
    }

    public string? RepeatText
    {
        get => _repeatText;
        set
        {
            if (_repeatText == value) return;
            _repeatText = value;
            Notify(nameof(RepeatText), nameof(IsRepeatInvalid));
            _onEdited();
        }
    }

    /// <summary>不是正整数时为 0，由校验提示。</summary>
    internal int RepeatCount => int.TryParse(_repeatText, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
        CultureInfo.InvariantCulture, out var value) ? value : 0;

    public bool IsRepeatInvalid => RepeatCount < 1;

    internal void SetIndex(int index) { if (Index == index) return; Index = index; Notify(nameof(Index), nameof(StageBadge)); }
    internal void SetSummary(string summary) { if (Summary == summary) return; Summary = summary; Notify(nameof(Summary)); }

    internal void SyncPacks(IReadOnlyList<ParameterPackItem> packs)
    {
        _syncing = true;
        try
        {
            _packs = packs;
            PackNames = [.. packs.Select(pack => string.IsNullOrWhiteSpace(pack.Name) ? "未命名参数包" : pack.Name.Trim())];
            _selectedPackIndex = PackId is { } id
                ? packs.Index().FirstOrDefault(item => item.Item.Id == id, (-1, null!)).Index
                : -1;
            Notify(nameof(PackNames), nameof(SelectedPackIndex));
        }
        finally
        {
            _syncing = false;
        }
    }

    internal RecipeStage ToModel() => new(PackId ?? Guid.Empty, ParseDuration(), UnitCode, RepeatCount);

    internal override ScheduleNodeEdit Clone() => new TimingStageEdit(PackId, _durationText, UnitCode, _repeatText, _onEdited);

    private StepParamValue ParseDuration()
    {
        var text = _durationText?.Trim() ?? "";
        return text.Length > 0
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && double.IsFinite(number)
            ? StepParamValue.FromNumber(number)
            : StepParamValue.InvalidNumber(text);
    }

    internal static TimingStageEdit FromModel(RecipeStage stage, Action onEdited)
    {
        var text = stage.Duration.IsInvalidNumber
            ? stage.Duration.Text
            : stage.Duration.Number?.ToString("G", CultureInfo.InvariantCulture) ?? stage.Duration.Text;
        return new(stage.PackId == Guid.Empty ? null : stage.PackId, text, stage.Unit,
            stage.RepeatCount.ToString(CultureInfo.InvariantCulture), onEdited);
    }
}

/// <summary>时序编辑器中的循环容器，可嵌套包裹多个阶段或子循环。</summary>
public sealed class TimingLoopEdit(string count, Action onEdited) : ScheduleNodeEdit, IScheduleContainer
{
    public List<ScheduleNodeEdit> Items { get; } = [];

    public string? CountText
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(CountText), nameof(IsCountInvalid));
            onEdited();
        }
    } = count;

    /// <summary>不是正整数时为 0，由校验提示。</summary>
    internal int Count => int.TryParse(CountText, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
        CultureInfo.InvariantCulture, out var value) ? value : 0;

    public bool IsCountInvalid => Count < 1;

    internal override ScheduleNodeEdit Clone()
    {
        var copy = new TimingLoopEdit(CountText ?? "", onEdited);
        ScheduleTreeEdit.Insert(copy, 0, [.. Items.Select(item => item.Clone())]);
        return copy;
    }
}
