using System.Globalization;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>单个步骤参数的编辑项，支持数值或枚举输入。</summary>
public sealed class StepParamEdit : EditNode
{
    private readonly string _functionCode;
    private readonly Func<string?> _getModeCode;
    private readonly Action<StepParamEdit> _onEdited;
    private string? _valueText;
    private int _choiceIndex = -1;

    internal StepParamEdit(
        string functionCode,
        StepParamSpec spec,
        StepParamValue? initial,
        Func<string?> getModeCode,
        Action<StepParamEdit> onEdited)
    {
        (_functionCode, Spec, _getModeCode, _onEdited) = (functionCode, spec, getModeCode, onEdited);
        ChoiceLabels = spec.Choices is { } choices ? [.. choices.Select(choice => choice.Label)] : [];
        if (initial is null) return;
        if (IsNumber)
            _valueText = initial.IsInvalidNumber ? initial.Text : initial.Number?.ToString("G", CultureInfo.InvariantCulture) ?? initial.Text;
        else if (spec.Choices is { } list && initial.Text is { } code)
            _choiceIndex = list.Index().FirstOrDefault(item => item.Item.Code == code, (-1, null!)).Index;
    }

    public StepParamSpec Spec { get; }
    public string Key => Spec.Key;
    public string Label => Spec.Label;
    public bool IsChoice => Spec.Kind == StepParamKind.Choice;
    public bool IsNumber => Spec.Kind == StepParamKind.Number;
    public IReadOnlyList<string> ChoiceLabels { get; }
    public string Unit => StepParameters.UnitOf(_functionCode, Spec, _getModeCode());
    public bool HasUnit => Unit.Length > 0;
    public string Error { get; private set; } = "";
    public bool HasError => Error.Length > 0;

    public string? ValueText
    {
        get => _valueText;
        set
        {
            if (_valueText == value) return;
            _valueText = value;
            Notify(nameof(ValueText));
            _onEdited(this);
        }
    }

    /// <summary>切换内容时下拉框会短暂写入 -1，忽略。</summary>
    public int ChoiceIndex
    {
        get => _choiceIndex;
        set
        {
            if (value < 0 || value >= ChoiceLabels.Count || _choiceIndex == value) return;
            _choiceIndex = value;
            Notify(nameof(ChoiceIndex), nameof(ChoiceCode));
            _onEdited(this);
        }
    }

    public string? ChoiceCode =>
        IsChoice && _choiceIndex >= 0 && Spec.Choices is { } list ? list[_choiceIndex].Code : null;

    internal StepParamValue? ToValue()
    {
        if (IsChoice) return ChoiceCode is { } code ? StepParamValue.FromText(code) : null;
        var text = _valueText?.Trim() ?? "";
        if (text.Length == 0) return null;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? StepParamValue.FromNumber(number)
            : StepParamValue.InvalidNumber(text);
    }

    internal void SetChoiceCodeQuiet(string code)
    {
        if (Spec.Choices is not { } list) return;
        var index = list.Index().FirstOrDefault(item => item.Item.Code == code, (-1, null!)).Index;
        if (index < 0 || _choiceIndex == index) return;
        _choiceIndex = index;
        Notify(nameof(ChoiceIndex), nameof(ChoiceCode));
    }

    internal void SetError(string error)
    {
        if (Error == error) return;
        Error = error;
        Notify(nameof(Error), nameof(HasError));
    }

    internal void NotifyUnitChanged() => Notify(nameof(Unit), nameof(HasUnit));
}

/// <summary>源与载步骤成对电压和电流上下限的编辑分组。</summary>
public sealed record StepLimitEdits(
    StepParamEdit VoltageMin,
    StepParamEdit VoltageMax,
    StepParamEdit CurrentMin,
    StepParamEdit CurrentMax);

/// <summary>测试配方中单个流程步骤的参数配置卡片。</summary>
public sealed class StepParamCard(
    Guid stepId,
    string stepNumber,
    string stepTitle,
    string functionCode,
    IReadOnlyList<StepParamEdit> parameters) : EditNode
{
    public Guid StepId { get; } = stepId;
    public string StepNumber { get; } = stepNumber;
    public string StepTitle { get; } = stepTitle;
    public string FunctionCode { get; } = functionCode;
    public IReadOnlyList<StepParamEdit> Params { get; } = parameters;
    public string StepBadge => $"#{StepNumber} {StepTitle}";
    public IReadOnlyList<StepParamEdit> Setpoints { get; } = [.. parameters.Take(2)];
    public StepLimitEdits? Limits { get; } = parameters.Count >= 6
        ? new(parameters[2], parameters[3], parameters[4], parameters[5])
        : null;
    public bool HasLimits => Limits is not null;
    public StepParamEdit? VoltageMin => Limits?.VoltageMin;
    public StepParamEdit? VoltageMax => Limits?.VoltageMax;
    public StepParamEdit? CurrentMin => Limits?.CurrentMin;
    public StepParamEdit? CurrentMax => Limits?.CurrentMax;
}

/// <summary>配方参数页右侧只读流程预览的一行。</summary>
public sealed class FlowPreviewRow(Guid? stepId, string number, int depth, bool isLoop, string summary) : EditNode
{
    public Guid? StepId { get; } = stepId;
    public string Number { get; } = number;
    public int Depth { get; } = depth;
    public bool IsLoop { get; } = isLoop;
    public string Summary { get; private set; } = summary;

    internal void SetSummary(string text)
    {
        if (Summary == text) return;
        Summary = text;
        Notify(nameof(Summary));
    }
}

/// <summary>构建模块/时间卡片、动态单位联动、只读流程预览与时序摘要。</summary>
internal static class FlowPreviewBuilder
{
    public static IReadOnlyList<StepParamCard> BuildModuleCards(
        StepPlan plan,
        Dictionary<Guid, Dictionary<string, StepParamValue>> paramStore,
        Dictionary<Guid, Dictionary<string, StepParamValue>> extraParams,
        Action<StepParamCard, StepParamEdit> onEdited)
    {
        extraParams.Clear();
        return [.. plan.ModuleParameterSteps().Select(step => BuildCard(step, paramStore, extraParams, onEdited))];
    }

    public static IReadOnlyList<StepParamCard> BuildTimingCards(
        StepPlan plan,
        Dictionary<Guid, Dictionary<string, StepParamValue>> timingStore,
        Dictionary<Guid, Dictionary<string, StepParamValue>> extraTimings,
        Action<StepParamCard, StepParamEdit> onEdited)
    {
        extraTimings.Clear();
        return [.. plan.TimingSteps().Select(step => BuildCard(step, timingStore, extraTimings, onEdited))];
    }

    private static StepParamCard BuildCard(
        FlowParameterStep step,
        Dictionary<Guid, Dictionary<string, StepParamValue>> store,
        Dictionary<Guid, Dictionary<string, StepParamValue>> extraParams,
        Action<StepParamCard, StepParamEdit> onEdited)
    {
        var specs = StepParameters.Of(step.FunctionCode, isEnd: false);
        var known = new HashSet<string>(specs.Select(spec => spec.Key), StringComparer.Ordinal);
        if (store.TryGetValue(step.StepId, out var stored))
        {
            var extra = stored.Where(entry => !known.Contains(entry.Key))
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
            if (extra.Count > 0) extraParams[step.StepId] = extra;
        }

        var choiceKey = FlowFunctions.IsTiming(step.FunctionCode)
            ? StepParameters.DurationUnitKey
            : StepParameters.LoadModeKey;
        List<StepParamEdit> edits = [];
        StepParamCard? card = null;
        string? GetMode() => edits.FirstOrDefault(item => item.Key == choiceKey)?.ChoiceCode;
        void Edited(StepParamEdit edit) => onEdited(card!, edit);
        foreach (var spec in specs)
            edits.Add(new StepParamEdit(step.FunctionCode, spec, stored?.GetValueOrDefault(spec.Key), GetMode, Edited));
        card = new StepParamCard(step.StepId, step.StepNumber, step.DisplayName, step.FunctionCode, edits);
        return card;
    }

    public static void SyncDynamicUnit(StepParamCard card, StepParamEdit edited)
    {
        if (card.FunctionCode == FlowFunctions.Load.Code)
            SyncChoiceAndValue(card, edited, StepParameters.LoadModeKey, StepParameters.LoadValueKey, "CC");
        else if (FlowFunctions.IsTiming(card.FunctionCode))
            SyncChoiceAndValue(card, edited, StepParameters.DurationUnitKey, StepParameters.DurationKey, "s");
    }

    private static void SyncChoiceAndValue(
        StepParamCard card, StepParamEdit edited, string choiceKey, string valueKey, string defaultChoice)
    {
        if (edited.Key == valueKey && !string.IsNullOrWhiteSpace(edited.ValueText))
        {
            var choice = card.Params.FirstOrDefault(param => param.Key == choiceKey);
            if (choice is not null && choice.ChoiceCode is null)
            {
                choice.SetChoiceCodeQuiet(defaultChoice);
                edited.NotifyUnitChanged();
            }
        }
        else if (edited.Key == choiceKey)
        {
            card.Params.FirstOrDefault(param => param.Key == valueKey)?.NotifyUnitChanged();
        }
    }

    public static IReadOnlyList<FlowPreviewRow> BuildPreviewRows(
        StepPlan plan,
        IReadOnlyDictionary<Guid, Dictionary<string, StepParamValue>> moduleStore,
        IReadOnlyDictionary<Guid, Dictionary<string, StepParamValue>> timingStore)
    {
        var rows = new List<FlowPreviewRow>();
        var number = 0;
        Collect(plan.Items, 0);
        return rows;

        void Collect(IReadOnlyList<PlanItem> items, int depth)
        {
            foreach (var item in items)
            {
                var indent = new string(' ', depth * 2);
                if (item is PlanLoop loop)
                {
                    rows.Add(new(null, "", depth, isLoop: true, $"{indent}循环 {loop.Count} 次"));
                    Collect(loop.Items, depth + 1);
                    continue;
                }
                var step = (PlanStep)item;
                var display = FlowFunctions.Find(step.FunctionCode)?.TextOf(step.IsEnd) ?? step.FunctionCode;
                rows.Add(new(step.StepId, $"{++number}", depth, isLoop: false,
                    FormatStepLine(indent, display, step.FunctionCode, step.IsEnd, step.StepId, moduleStore, timingStore)));
            }
        }
    }

    public static string FormatStepLine(
        string indent,
        string display,
        string functionCode,
        bool isEnd,
        Guid stepId,
        IReadOnlyDictionary<Guid, Dictionary<string, StepParamValue>> moduleStore,
        IReadOnlyDictionary<Guid, Dictionary<string, StepParamValue>> timingStore)
    {
        var store = FlowFunctions.IsTiming(functionCode) ? timingStore : moduleStore;
        if (isEnd || !store.TryGetValue(stepId, out var values) || values.Count == 0) return $"{indent}{display}";
        var summary = StepParameters.FormatSummary(functionCode, isEnd: false, values);
        return summary.Length > 0 ? $"{indent}{display} · {summary}" : $"{indent}{display}";
    }

    public static string FormatScheduleSummary(RecipeTimeline? timeline)
    {
        if (timeline is null || !timeline.HasContent) return "";
        var totalText = timeline.IsOverflow && timeline.TargetDurationSeconds is null
            ? "总时长：超出可计算范围"
            : timeline.TargetDurationSeconds is { } target
                ? $"总时长：{StepParameters.FormatDuration(target)}（单轮 {(timeline.IsOverflow ? "溢出" : StepParameters.FormatDuration(timeline.CycleDurationSeconds))}）"
                : $"总时长：{StepParameters.FormatDuration(timeline.TotalDurationSeconds)}";
        var parts = new List<string>(5) { totalText };
        if (timeline.IsTruncated)
            parts.Add($"仅展开前 {StepParameters.FormatDuration(timeline.ExpandedDurationSeconds)}");
        if (timeline.IsFlowStepOverflow) parts.Add("步骤时长溢出");
        else if (timeline.FlowStepDurationSeconds > 0)
            parts.Add($"单次步骤时长 {StepParameters.FormatDuration(timeline.FlowStepDurationSeconds)}");
        if (timeline.InvalidStageCount > 0) parts.Add($"{timeline.InvalidStageCount} 处待完善");
        return string.Join(" · ", parts);
    }
}
