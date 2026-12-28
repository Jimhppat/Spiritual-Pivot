using System.Text.Json;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Persistence;

/// <summary>流程步骤（含延时）与参数映射表的 JSON 读写。</summary>
internal static class StepPlanFormat
{
    public const string StepsField = "steps";
    private const string IdField = "id";
    private const string FunctionField = "function";
    private const string EndField = "end";
    private const string ContactorField = "contactor";
    private const string DurationField = "duration";
    private const string UnitField = "unit";
    private const string RepeatField = "repeat";
    private const string ItemsField = "items";

    private static readonly Dictionary<string, int> ParamOrder = new(StringComparer.Ordinal)
    {
        [StepParameters.VoltageKey] = 0,
        [StepParameters.CurrentLimitKey] = 1,
        [StepParameters.LoadModeKey] = 2,
        [StepParameters.LoadValueKey] = 3,
        [StepParameters.VoltageMinKey] = 4,
        [StepParameters.VoltageMaxKey] = 5,
        [StepParameters.CurrentMinKey] = 6,
        [StepParameters.CurrentMaxKey] = 7
    };

    public static void Write(Utf8JsonWriter writer, StepPlan plan) => WriteItems(writer, StepsField, plan.Items);

    private static void WriteItems(Utf8JsonWriter writer, string name, IReadOnlyList<PlanItem> items)
    {
        writer.WriteStartArray(name);
        foreach (var item in items)
        {
            writer.WriteStartObject();
            if (item is PlanStep step) WriteStep(writer, step);
            else if (item is PlanLoop loop)
            {
                writer.WriteNumber(RepeatField, loop.Count);
                WriteItems(writer, ItemsField, loop.Items);
            }
            else
            {
                throw new InvalidDataException($"不支持的流程项类型：{item?.GetType().Name ?? "null"}。");
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void WriteStep(Utf8JsonWriter writer, PlanStep step)
    {
        writer.WriteString(IdField, step.StepId.ToString("D"));
        writer.WriteString(FunctionField, step.FunctionCode);
        if (step.IsEnd) writer.WriteBoolean(EndField, true);
        if (step.Contactor is { } contactor)
        {
            if (!FlowFunctions.IsPlc(step.FunctionCode))
                throw new InvalidDataException($"步骤“{step.FunctionCode}”不能保存接触器类型。");
            if (PlcContactorTypes.Find(contactor) is null)
                throw new InvalidDataException($"步骤不支持的接触器类型“{contactor}”。");
            if (contactor != PlcContactorTypes.Default.Code)
                writer.WriteString(ContactorField, contactor);
        }
        if (step.Delay is not { } delay) return;
        if (!FlowFunctions.IsTiming(step.FunctionCode))
            throw new InvalidDataException($"步骤“{step.FunctionCode}”不能保存延时时长。");
        if (!StepParameters.TryConvertDelaySeconds(delay.Duration, delay.Unit, out _))
            throw new InvalidDataException("流程步骤的延时时长或单位无效。");
        writer.WriteNumber(DurationField, delay.Duration.Number!.Value);
        writer.WriteString(UnitField, delay.Unit);
    }

    public static StepPlan Read(JsonFields owner) => new(ReadItems(owner, StepsField));

    private static PlanItem[] ReadItems(JsonFields owner, string name) => [.. owner.Items(name).Select(PlanItem (element) =>
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(RepeatField, out _))
            return ReadStep(element);
        var loop = new JsonFields(element, "循环", RepeatField, ItemsField);
        var repeat = loop.Integer(RepeatField);
        if (repeat < 1) throw new InvalidDataException("循环次数必须为正整数。");
        return new PlanLoop(repeat, ReadItems(loop, ItemsField));
    })];

    private static PlanStep ReadStep(JsonElement element)
    {
        var step = new JsonFields(element, "步骤", IdField, FunctionField, EndField, ContactorField, DurationField, UnitField);
        var id = step.Id(IdField);
        if (id == Guid.Empty) throw new InvalidDataException("步骤标识不能为空 UUID。");
        var code = step.Text(FunctionField);
        if (string.IsNullOrWhiteSpace(code) || code.Any(char.IsControl))
            throw new InvalidDataException("步骤字段“function”不能为空或包含控制字符。");
        var isEnd = step.Has(EndField) && step.Flag(EndField);
        string? contactor = null;
        if (step.Has(ContactorField))
        {
            if (!FlowFunctions.IsPlc(code))
                throw new InvalidDataException($"步骤“{code}”不支持接触器类型字段。");
            contactor = step.Text(ContactorField);
            if (PlcContactorTypes.Find(contactor) is null)
                throw new InvalidDataException($"步骤不支持的接触器类型“{contactor}”。");
        }
        StepDelay? delay = null;
        if (step.Has(DurationField) || step.Has(UnitField))
        {
            if (!FlowFunctions.IsTiming(code) || isEnd)
                throw new InvalidDataException($"步骤“{code}”不支持延时字段。");
            var duration = step.Number(DurationField);
            if (duration <= 0)
                throw new InvalidDataException("延时步骤字段“duration”必须大于 0。");
            var unit = step.Has(UnitField) ? step.Text(UnitField) : "s";
            if (!StepParameters.IsValidDelayUnit(unit))
                throw new InvalidDataException($"延时步骤不支持的时间单位“{unit}”。");
            var value = StepParamValue.FromNumber(duration);
            if (!StepParameters.TryConvertDelaySeconds(value, unit, out _))
                throw new InvalidDataException("延时步骤的延时时长换算后超出可计算范围。");
            delay = new(value, unit);
        }
        return new(id, code, isEnd, delay, contactor);
    }

    public static void WriteParamMap(Utf8JsonWriter writer, string propertyName, IReadOnlyDictionary<string, StepParamValue> values)
    {
        writer.WriteStartObject(propertyName);
        foreach (var key in values.Keys
            .OrderBy(key => ParamOrder.TryGetValue(key, out var idx) ? idx : int.MaxValue)
            .ThenBy(key => key, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl))
                throw new InvalidDataException("步骤参数名不能为空或包含控制字符。");
            var value = values[key];
            if (value.IsNumber && value.Number is { } number && double.IsFinite(number))
                writer.WriteNumber(key, number);
            else if (!value.IsNumber && value.Text is { } text && !text.Any(char.IsControl))
                writer.WriteString(key, text);
            else
                throw new InvalidDataException($"步骤参数“{key}”数值无效。");
        }
        writer.WriteEndObject();
    }

    public static Dictionary<string, StepParamValue> ReadParamMap(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("步骤参数必须为 JSON 对象。");
        var values = new Dictionary<string, StepParamValue>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(property.Name) || property.Name.Any(char.IsControl))
                throw new InvalidDataException("步骤参数名不能为空或包含控制字符。");
            var value = property.Value.ValueKind switch
            {
                JsonValueKind.Number when property.Value.TryGetDouble(out var number) && double.IsFinite(number) => StepParamValue.FromNumber(number),
                JsonValueKind.String when property.Value.GetString() is { } text && !text.Any(char.IsControl) => StepParamValue.FromText(text),
                _ => throw new InvalidDataException($"步骤参数“{property.Name}”必须为有限数值或字符串。")
            };
            if (!values.TryAdd(property.Name, value))
                throw new InvalidDataException($"步骤参数包含重复的“{property.Name}”字段。");
        }
        return values;
    }
}
