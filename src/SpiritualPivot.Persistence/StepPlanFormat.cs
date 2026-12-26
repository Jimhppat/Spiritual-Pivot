using System.Text.Json;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Persistence;

/// <summary>配方中步骤编排部分的读写。</summary>
internal static class StepPlanFormat
{
    public const string StepsField = "steps";
    private const string FunctionField = "function";
    private const string EndField = "end";
    private const string RepeatField = "repeat";
    private const string ItemsField = "items";

    public static void Write(Utf8JsonWriter writer, StepPlan plan) => WriteItems(writer, StepsField, plan.Items);

    private static void WriteItems(Utf8JsonWriter writer, string name, IReadOnlyList<PlanItem> items)
    {
        writer.WriteStartArray(name);
        foreach (var item in items)
        {
            writer.WriteStartObject();
            if (item is PlanStep step)
            {
                writer.WriteString(FunctionField, step.FunctionCode);
                if (step.IsEnd) writer.WriteBoolean(EndField, true);
            }
            else if (item is PlanLoop loop)
            {
                writer.WriteNumber(RepeatField, loop.Count);
                WriteItems(writer, ItemsField, loop.Items);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    public static StepPlan Read(JsonFields recipe) => new(ReadItems(recipe, StepsField));

    private static PlanItem[] ReadItems(JsonFields owner, string name) => [.. owner.Items(name).Select(PlanItem (element) =>
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(RepeatField, out _))
        {
            var step = new JsonFields(element, "步骤", FunctionField, EndField);
            var code = step.Text(FunctionField);
            if (string.IsNullOrWhiteSpace(code) || code.Any(char.IsControl))
                throw new InvalidDataException("步骤字段“function”不能为空或包含控制字符。");
            return new PlanStep(code, step.Has(EndField) && step.Flag(EndField));
        }

        var loop = new JsonFields(element, "循环", RepeatField, ItemsField);
        return new PlanLoop(loop.Integer(RepeatField), ReadItems(loop, ItemsField));
    })];
}
