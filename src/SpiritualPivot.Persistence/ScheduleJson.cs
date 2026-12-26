using System.Text.Json;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Persistence;

/// <summary>配方串行时序组、阶段树与时长的 JSON 编解码辅助。</summary>
internal static class ScheduleJson
{
    public const string TotalDurationField = "totalDuration";
    public const string StagesField = "stages";
    public const string ScheduleGroupsField = "scheduleGroups";
    private const string IdField = "id";
    private const string NameField = "name";
    private const string PackIdField = "packId";
    private const string DurationField = "duration";
    private const string UnitField = "unit";
    private const string RepeatField = "repeat";
    private const string ItemsField = "items";

    public static void WriteDuration(Utf8JsonWriter writer, string propertyName, RecipeDuration duration, string label)
    {
        if (!StepParameters.TryConvertDurationSeconds(duration.Duration, duration.Unit, out _))
            throw new InvalidDataException($"{label}或单位无效。");
        writer.WriteStartObject(propertyName);
        writer.WriteNumber(DurationField, duration.Duration.Number!.Value);
        writer.WriteString(UnitField, duration.Unit);
        writer.WriteEndObject();
    }

    public static RecipeDuration ReadDuration(JsonElement element, string label)
    {
        var fields = new JsonFields(element, label, DurationField, UnitField);
        var duration = fields.Number(DurationField);
        var unit = fields.Text(UnitField);
        var value = StepParamValue.FromNumber(duration);
        if (!StepParameters.TryConvertDurationSeconds(value, unit, out _))
            throw new InvalidDataException($"{label}必须为有效正数且单位为 s、min 或 h。");
        return new(value, unit);
    }

    public static void WriteGroups(Utf8JsonWriter writer, IReadOnlyList<RecipeScheduleGroup> groups)
    {
        var seen = new HashSet<Guid>();
        writer.WriteStartArray(ScheduleGroupsField);
        foreach (var group in groups)
        {
            if (group.Id == Guid.Empty) throw new InvalidDataException("时序组标识不能为空。");
            if (!seen.Add(group.Id)) throw new InvalidDataException($"时序组标识“{group.Id:D}”重复。");
            var name = ValidateGroupName(group.Name);
            if (group.Items.Count == 0) throw new InvalidDataException($"时序组“{name}”不能为空。");

            writer.WriteStartObject();
            writer.WriteString(IdField, group.Id.ToString("D"));
            writer.WriteString(NameField, name);
            if (group.TotalDuration is { } gd) WriteDuration(writer, TotalDurationField, gd, "组总时长");
            WriteScheduleItems(writer, ItemsField, group.Items, 0);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    public static RecipeScheduleGroup[] ReadGroups(JsonFields root)
    {
        var seen = new HashSet<Guid>();
        var list = new List<RecipeScheduleGroup>();
        foreach (var element in root.Items(ScheduleGroupsField))
        {
            var group = new JsonFields(element, "时序组", IdField, NameField, TotalDurationField, ItemsField);
            var id = group.Id(IdField);
            if (id == Guid.Empty) throw new InvalidDataException("时序组字段“id”不能为空 UUID。");
            if (!seen.Add(id)) throw new InvalidDataException($"时序组包含重复的标识“{id:D}”。");
            var name = ValidateGroupName(group.Text(NameField));
            var total = group.Has(TotalDurationField) ? ReadDuration(group.Object(TotalDurationField), "组总时长") : null;
            var items = ReadScheduleItems(group, ItemsField, 0);
            if (items.Length == 0) throw new InvalidDataException("时序组字段“items”不能为空。");
            list.Add(new(id, name, items, total));
        }
        return [.. list];
    }

    public static void WriteScheduleItems(Utf8JsonWriter writer, string propertyName, IReadOnlyList<RecipeScheduleItem> items, int depth)
    {
        if (depth > StepPlanAnalysis.MaxDepth) throw new InvalidDataException($"时序循环嵌套不能超过 {StepPlanAnalysis.MaxDepth} 层。");
        writer.WriteStartArray(propertyName);
        foreach (var item in items)
        {
            writer.WriteStartObject();
            if (item is RecipeStageLoop loop)
            {
                if (loop.Count < 1) throw new InvalidDataException("时序循环次数必须为正整数。");
                if (loop.Items.Count == 0) throw new InvalidDataException("时序循环不能为空。");
                writer.WriteNumber(RepeatField, loop.Count);
                WriteScheduleItems(writer, ItemsField, loop.Items, depth + 1);
            }
            else if (item is RecipeStage stage)
            {
                if (stage.PackId == Guid.Empty) throw new InvalidDataException("时序阶段缺少有效的参数包标识。");
                if (!StepParameters.TryConvertDurationSeconds(stage.Duration, stage.Unit, out _))
                    throw new InvalidDataException("时序阶段的运行时长或单位无效。");
                if (stage.RepeatCount < 1) throw new InvalidDataException("时序阶段循环次数必须为正整数。");
                writer.WriteString(PackIdField, stage.PackId.ToString("D"));
                writer.WriteNumber(DurationField, stage.Duration.Number!.Value);
                writer.WriteString(UnitField, stage.Unit);
                if (stage.RepeatCount != 1) writer.WriteNumber(RepeatField, stage.RepeatCount);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    public static RecipeScheduleItem[] ReadScheduleItems(JsonFields owner, string propertyName, int depth)
    {
        if (depth > StepPlanAnalysis.MaxDepth) throw new InvalidDataException($"时序循环嵌套不能超过 {StepPlanAnalysis.MaxDepth} 层。");
        return [.. owner.Items(propertyName).Select(RecipeScheduleItem (element) =>
        {
            if (element.ValueKind == JsonValueKind.Object && (element.TryGetProperty(ItemsField, out _)
                || (element.TryGetProperty(RepeatField, out _) && !element.TryGetProperty(PackIdField, out _))))
            {
                var loop = new JsonFields(element, "时序循环", RepeatField, ItemsField);
                var count = loop.Integer(RepeatField);
                if (count < 1) throw new InvalidDataException("时序循环字段“repeat”必须为正整数。");
                var children = ReadScheduleItems(loop, ItemsField, depth + 1);
                if (children.Length == 0) throw new InvalidDataException("时序循环字段“items”不能为空。");
                return new RecipeStageLoop(count, children);
            }

            var stage = new JsonFields(element, "时序阶段", PackIdField, DurationField, UnitField, RepeatField);
            var packId = stage.Id(PackIdField);
            if (packId == Guid.Empty) throw new InvalidDataException("时序阶段字段“packId”不能为空 UUID。");
            var duration = stage.Number(DurationField);
            if (duration <= 0) throw new InvalidDataException("时序阶段字段“duration”必须大于 0。");
            var unit = stage.Text(UnitField);
            if (!StepParameters.IsValidDurationUnit(unit))
                throw new InvalidDataException($"时序阶段不支持的时间单位“{unit}”。");
            var durationValue = StepParamValue.FromNumber(duration);
            if (!StepParameters.TryConvertDurationSeconds(durationValue, unit, out _))
                throw new InvalidDataException("时序阶段的运行时长换算后超出可计算范围。");
            var repeat = stage.Has(RepeatField) ? stage.Integer(RepeatField) : 1;
            if (repeat < 1) throw new InvalidDataException("时序阶段字段“repeat”必须为正整数。");
            return new RecipeStage(packId, durationValue, unit, repeat);
        })];
    }

    private static string ValidateGroupName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("时序组名称不能为空或纯空白。");
        var trimmed = value.Trim();
        if (trimmed.Length > RecipeScheduleGroup.MaxNameLength)
            throw new InvalidDataException($"时序组名称长度不能超过 {RecipeScheduleGroup.MaxNameLength} 个字符。");
        if (trimmed.Any(char.IsControl))
            throw new InvalidDataException("时序组名称不能包含换行或控制字符。");
        return trimmed;
    }
}
