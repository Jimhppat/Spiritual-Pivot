using System.Globalization;

namespace SpiritualPivot.Kernel.Steps;

/// <summary>步骤参数输入种类。</summary>
public enum StepParamKind { Number, Choice }

/// <summary>枚举型步骤参数的一个可选项。</summary>
public sealed record StepParamChoice(string Code, string Label, string? ValueUnit = null);

/// <summary>步骤中单个参数的定义。</summary>
public sealed record StepParamSpec(
    string Key,
    string Label,
    StepParamKind Kind,
    string Unit = "",
    IReadOnlyList<StepParamChoice>? Choices = null,
    bool AllowZero = false);

/// <summary>步骤参数的值：有限数值或选项码。</summary>
public sealed record StepParamValue
{
    private StepParamValue(double? number, string? text, bool isNumber, bool isInvalidNumber) =>
        (Number, Text, IsNumber, IsInvalidNumber) = (number, text, isNumber, isInvalidNumber);

    public double? Number { get; }
    public string? Text { get; }
    public bool IsNumber { get; }
    public bool IsInvalidNumber { get; }

    public static StepParamValue FromNumber(double value) => new(value, null, isNumber: true, isInvalidNumber: false);
    public static StepParamValue FromText(string value) => new(null, value, isNumber: false, isInvalidNumber: false);
    public static StepParamValue InvalidNumber(string raw) => new(null, raw, isNumber: true, isInvalidNumber: true);
}

/// <summary>源、载与时间步骤的参数定义、校验与摘要格式化。</summary>
public static class StepParameters
{
    public const string VoltageKey = "voltage";
    public const string CurrentLimitKey = "currentLimit";
    public const string LoadModeKey = "mode";
    public const string LoadValueKey = "value";
    public const string VoltageMinKey = "voltageMin";
    public const string VoltageMaxKey = "voltageMax";
    public const string CurrentMinKey = "currentMin";
    public const string CurrentMaxKey = "currentMax";
    public const string DurationKey = "duration";
    public const string DurationUnitKey = "unit";

    public static IReadOnlyList<StepParamChoice> LoadChoices { get; } =
    [
        new("CC", "恒流", "A"),
        new("CV", "恒压", "V"),
        new("CP", "恒功率", "W"),
        new("CR", "恒阻", "Ω"),
        new("LED", "LED", "A")
    ];

    public static IReadOnlyList<StepParamChoice> DurationUnitChoices { get; } =
    [
        new("s", "秒", "s"),
        new("min", "分钟", "min"),
        new("h", "小时", "h")
    ];

    private static readonly StepParamSpec[] LimitSpecs =
    [
        new(VoltageMinKey, "电压下限", StepParamKind.Number, "V", AllowZero: true),
        new(VoltageMaxKey, "电压上限", StepParamKind.Number, "V"),
        new(CurrentMinKey, "电流下限", StepParamKind.Number, "A", AllowZero: true),
        new(CurrentMaxKey, "电流上限", StepParamKind.Number, "A")
    ];

    private static readonly IReadOnlyList<StepParamSpec> PowerSpecs =
    [
        new(VoltageKey, "输出电压", StepParamKind.Number, "V"),
        new(CurrentLimitKey, "限流", StepParamKind.Number, "A"),
        .. LimitSpecs
    ];

    private static readonly IReadOnlyList<StepParamSpec> LoadSpecs =
    [
        new(LoadModeKey, "模式", StepParamKind.Choice, Choices: LoadChoices),
        new(LoadValueKey, "设定值", StepParamKind.Number),
        .. LimitSpecs
    ];

    private static readonly IReadOnlyList<StepParamSpec> WaitSpecs =
    [
        new(DurationKey, "时长", StepParamKind.Number),
        new(DurationUnitKey, "单位", StepParamKind.Choice, Choices: DurationUnitChoices)
    ];

    /// <summary>返回指定步骤允许的参数定义，闭合步骤无参数。</summary>
    public static IReadOnlyList<StepParamSpec> Of(string functionCode, bool isEnd) => isEnd ? []
        : functionCode == FlowFunctions.Power.Code ? PowerSpecs
        : functionCode == FlowFunctions.Load.Code ? LoadSpecs
        : functionCode == FlowFunctions.Wait.Code ? WaitSpecs
        : [];

    /// <summary>解析参数当前显示的单位，拉载设定值与时长随选项变化。</summary>
    public static string UnitOf(string functionCode, StepParamSpec spec, string? modeCode)
    {
        if (spec.Key == LoadValueKey && functionCode == FlowFunctions.Load.Code)
            return LoadChoices.FirstOrDefault(choice => choice.Code == modeCode)?.ValueUnit ?? "";
        if (spec.Key == DurationKey && functionCode == FlowFunctions.Wait.Code)
            return DurationUnitChoices.FirstOrDefault(choice => choice.Code == modeCode)?.ValueUnit ?? "";
        return spec.Unit;
    }

    /// <summary>判断时间单位码是否为 s / min / h。</summary>
    public static bool IsValidDurationUnit(string? unit) => TryDurationMultiplier(unit, out _);

    /// <summary>将时长数值与单位码换算为有限正秒数。</summary>
    public static bool TryConvertDurationSeconds(StepParamValue? duration, string? unit, out double seconds)
    {
        seconds = 0;
        if (duration is not { IsNumber: true, IsInvalidNumber: false, Number: { } raw }
            || !double.IsFinite(raw) || raw <= 0)
            return false;
        if (!TryDurationMultiplier(unit, out var multiplier)) return false;
        var result = raw * multiplier;
        if (!double.IsFinite(result) || result <= 0) return false;
        seconds = result;
        return true;
    }

    /// <summary>解析时间步骤的秒数，缺省单位按秒计算。</summary>
    public static bool TryGetDurationSeconds(IReadOnlyDictionary<string, StepParamValue> values, out double seconds)
    {
        seconds = 0;
        if (!values.TryGetValue(DurationKey, out var duration)) return false;
        var unit = "s";
        if (values.TryGetValue(DurationUnitKey, out var unitValue))
        {
            if (unitValue.IsNumber || unitValue.Text is null) return false;
            unit = unitValue.Text;
        }
        return TryConvertDurationSeconds(duration, unit, out seconds);
    }

    /// <summary>将秒数格式化为紧凑可读时长（如 30s、1m 30s、1h 30m）。</summary>
    public static string FormatDuration(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return "0s";
        if (seconds < 60)
        {
            var rounded = Math.Round(seconds, 3);
            return rounded >= 60 ? "1m" : $"{Fmt(rounded)}s";
        }
        var totalHours = Math.Floor(seconds / 3600);
        var remAfterHours = seconds - totalHours * 3600;
        var minutes = Math.Floor(remAfterHours / 60);
        var secs = Math.Round(remAfterHours - minutes * 60, 3);
        if (secs >= 60) { secs = 0; minutes++; }
        if (minutes >= 60) { minutes = 0; totalHours++; }

        var parts = new List<string>(3);
        if (totalHours > 0) parts.Add($"{Fmt(totalHours)}h");
        if (minutes > 0) parts.Add($"{Fmt(minutes)}m");
        if (secs > 0) parts.Add($"{Fmt(secs)}s");
        return parts.Count > 0 ? string.Join(" ", parts) : "0s";
    }

    /// <summary>生成步骤卡片与只读预览的紧凑参数摘要。</summary>
    public static string FormatSummary(string functionCode, bool isEnd, IReadOnlyDictionary<string, StepParamValue> values)
    {
        if (isEnd || values.Count == 0) return "";
        var parts = new List<string>(4);
        AppendSetpoints(functionCode, values, parts);
        if (FormatRange(values, VoltageMinKey, VoltageMaxKey, "V", "V") is { Length: > 0 } vRange) parts.Add(vRange);
        if (FormatRange(values, CurrentMinKey, CurrentMaxKey, "I", "A") is { Length: > 0 } iRange) parts.Add(iRange);
        return string.Join(" · ", parts);
    }

    /// <summary>校验步骤的参数值、上下限范围与时长换算溢出。</summary>
    public static void Validate(
        FlowFunction function,
        bool isEnd,
        IReadOnlyDictionary<string, StepParamValue> parameters,
        Action<string, string?> report)
    {
        if (isEnd)
        {
            if (parameters.Count > 0) report($"“{function.TextOf(true)}”不能设置参数。", null);
            return;
        }

        var specs = Of(function.Code, isEnd: false).ToDictionary(spec => spec.Key, StringComparer.Ordinal);
        foreach (var (key, value) in parameters)
            ValidateEntry(specs, key, value, report);

        if (function.Code == FlowFunctions.Load.Code && parameters.ContainsKey(LoadValueKey) && !parameters.ContainsKey(LoadModeKey))
            report("设置“设定值”前须先选择“模式”。", LoadModeKey);

        if (function.Code == FlowFunctions.Wait.Code && TryValidNumber(parameters, DurationKey, allowZero: false, out _))
        {
            var unitValid = !parameters.TryGetValue(DurationUnitKey, out var unitVal)
                || (!unitVal.IsNumber && TryDurationMultiplier(unitVal.Text, out _));
            if (unitValid && !TryGetDurationSeconds(parameters, out _))
                report("“时长”换算后超出可计算范围。", DurationKey);
        }

        ValidateRange(parameters, VoltageMinKey, VoltageMaxKey, "电压下限", "电压上限", report);
        ValidateRange(parameters, CurrentMinKey, CurrentMaxKey, "电流下限", "电流上限", report);
    }

    private static bool TryDurationMultiplier(string? code, out double multiplier)
    {
        multiplier = code switch { "s" => 1d, "min" => 60d, "h" => 3600d, _ => 0d };
        return multiplier > 0;
    }

    private static void ValidateEntry(Dictionary<string, StepParamSpec> specs, string key, StepParamValue value, Action<string, string?> report)
    {
        if (!specs.TryGetValue(key, out var spec))
        {
            report($"不支持的参数“{key}”。", key);
            return;
        }
        if (spec.Kind == StepParamKind.Number)
        {
            var valid = value.IsNumber && !value.IsInvalidNumber && value.Number is { } number && double.IsFinite(number)
                && (spec.AllowZero ? number >= 0 : number > 0);
            if (!valid) report(spec.AllowZero ? $"“{spec.Label}”须为不小于 0 的数值。" : $"“{spec.Label}”须为大于 0 的数值。", key);
            return;
        }
        if (value.IsNumber || value.Text is not { } code || spec.Choices?.Any(choice => choice.Code == code) != true)
            report($"“{spec.Label}”不支持“{value.Text}”。", key);
    }

    private static void ValidateRange(
        IReadOnlyDictionary<string, StepParamValue> values,
        string minKey,
        string maxKey,
        string minLabel,
        string maxLabel,
        Action<string, string?> report)
    {
        if (TryValidNumber(values, minKey, allowZero: true, out var min)
            && TryValidNumber(values, maxKey, allowZero: false, out var max)
            && min > max)
        {
            report($"“{minLabel}”不能大于“{maxLabel}”。", minKey);
        }
    }

    private static void AppendSetpoints(string functionCode, IReadOnlyDictionary<string, StepParamValue> values, List<string> parts)
    {
        if (functionCode == FlowFunctions.Power.Code)
        {
            if (TryValidNumber(values, VoltageKey, false, out var v)) parts.Add($"{Fmt(v)} V");
            if (TryValidNumber(values, CurrentLimitKey, false, out var c)) parts.Add($"{Fmt(c)} A");
            return;
        }
        if (functionCode == FlowFunctions.Wait.Code)
        {
            if (TryGetDurationSeconds(values, out var sec)) parts.Add(FormatDuration(sec));
            return;
        }
        if (functionCode != FlowFunctions.Load.Code) return;
        var modeCode = values.TryGetValue(LoadModeKey, out var m) && !m.IsNumber ? m.Text : null;
        var choice = LoadChoices.FirstOrDefault(item => item.Code == modeCode);
        var loadParts = new List<string>(2);
        if (choice is not null) loadParts.Add(choice.Label);
        if (TryValidNumber(values, LoadValueKey, false, out var val))
            loadParts.Add(choice?.ValueUnit is { Length: > 0 } unit ? $"{Fmt(val)} {unit}" : Fmt(val));
        if (loadParts.Count > 0) parts.Add(string.Join(" ", loadParts));
    }

    private static string FormatRange(IReadOnlyDictionary<string, StepParamValue> values, string minKey, string maxKey, string prefix, string unit)
    {
        var hasMin = TryValidNumber(values, minKey, allowZero: true, out var min);
        var hasMax = TryValidNumber(values, maxKey, allowZero: false, out var max);
        if (hasMin && hasMax) return $"{prefix}:{Fmt(min)}~{Fmt(max)}{unit}";
        if (hasMin) return $"{prefix}>={Fmt(min)}{unit}";
        if (hasMax) return $"{prefix}<={Fmt(max)}{unit}";
        return "";
    }

    private static bool TryValidNumber(IReadOnlyDictionary<string, StepParamValue> values, string key, bool allowZero, out double number)
    {
        if (values.TryGetValue(key, out var value) && value.IsNumber && !value.IsInvalidNumber
            && value.Number is { } raw && double.IsFinite(raw) && (allowZero ? raw >= 0 : raw > 0))
        {
            number = raw;
            return true;
        }
        number = 0;
        return false;
    }

    private static string Fmt(double value) => value.ToString("G", CultureInfo.InvariantCulture);
}
