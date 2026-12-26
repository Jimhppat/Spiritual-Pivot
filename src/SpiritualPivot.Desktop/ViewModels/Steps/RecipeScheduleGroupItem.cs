using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>时序编辑器中的单个串行时序组：持有名称、可选组总时长与组内时序树。</summary>
public sealed class ScheduleGroupItem : EditNode
{
    private static readonly IReadOnlyList<string> DefaultDurationUnits =
        [.. StepParameters.DurationUnitChoices.Select(choice => choice.Label)];

    private readonly Action _onEdited;
    private string _name;
    private string? _totalDurationText;
    private int _totalDurationUnitIndex = 1;

    internal ScheduleGroupItem(Guid id, string name, Action onEdited)
    {
        (Id, _name, _onEdited) = (id, name, onEdited);
    }

    public Guid Id { get; }
    public ScheduleTreeEdit Tree { get; } = new();
    public IReadOnlyList<string> DurationUnitLabels => DefaultDurationUnits;
    public string TotalDurationUnitCode => StepParameters.DurationUnitChoices[_totalDurationUnitIndex].Code;
    public string Error { get; private set; } = "";
    public bool HasError => Error.Length > 0;
    public string TotalDurationError { get; private set; } = "";
    public bool HasTotalDurationError => TotalDurationError.Length > 0;
    public string DurationBadge { get; private set; } = "";
    public bool HasDurationBadge => DurationBadge.Length > 0;
    public bool IsSelected { get; private set; }

    public string Name
    {
        get => _name;
        set
        {
            var next = value ?? "";
            if (_name == next) return;
            _name = next;
            Notify(nameof(Name));
            _onEdited();
        }
    }

    public string? TotalDurationText
    {
        get => _totalDurationText;
        set
        {
            if (_totalDurationText == value) return;
            _totalDurationText = value;
            Notify(nameof(TotalDurationText));
            _onEdited();
        }
    }

    /// <summary>切换选中时序组时下拉框会短暂写入 -1，忽略。</summary>
    public int TotalDurationUnitIndex
    {
        get => _totalDurationUnitIndex;
        set
        {
            if (value < 0 || value >= DurationUnitLabels.Count || _totalDurationUnitIndex == value) return;
            _totalDurationUnitIndex = value;
            Notify(nameof(TotalDurationUnitIndex), nameof(TotalDurationUnitCode));
            _onEdited();
        }
    }

    internal void SetSelected(bool selected) { if (IsSelected == selected) return; IsSelected = selected; Notify(nameof(IsSelected)); }
    internal void SetError(string error) { if (Error == error) return; Error = error; Notify(nameof(Error), nameof(HasError)); }

    internal void SetTotalDurationError(string error)
    {
        if (TotalDurationError == error) return;
        TotalDurationError = error;
        Notify(nameof(TotalDurationError), nameof(HasTotalDurationError));
    }

    internal void SetDurationBadge(string badge)
    {
        if (DurationBadge == badge) return;
        DurationBadge = badge;
        Notify(nameof(DurationBadge), nameof(HasDurationBadge));
    }

    internal (RecipeScheduleGroup Group, Dictionary<RecipeScheduleItem, ScheduleNodeEdit> Sources) ToModel()
    {
        var (items, sources) = Tree.Build();
        var total = RecipeScheduleOps.ParseOptionalDuration(_totalDurationText, TotalDurationUnitCode);
        return (new RecipeScheduleGroup(Id, _name, items, total), sources);
    }

    internal ScheduleGroupItem Clone(Guid newId, string newName)
    {
        var copy = new ScheduleGroupItem(newId, newName, _onEdited)
        {
            _totalDurationText = _totalDurationText,
            _totalDurationUnitIndex = _totalDurationUnitIndex
        };
        var (items, _) = Tree.Build();
        copy.Tree.Load(items, _onEdited);
        return copy;
    }

    internal static ScheduleGroupItem FromModel(RecipeScheduleGroup group, Action onEdited)
    {
        var item = new ScheduleGroupItem(group.Id, group.Name, onEdited);
        (item._totalDurationText, item._totalDurationUnitIndex) = RecipeScheduleOps.ReadDurationFields(group.TotalDuration);
        item.Tree.Load(group.Items, onEdited);
        return item;
    }
}
