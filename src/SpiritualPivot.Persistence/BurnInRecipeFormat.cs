using System.Text.Json;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Persistence;

/// <summary>.burnin 配方 JSON 序列化与严格结构校验。</summary>
internal static class BurnInRecipeFormat
{
    private const string Label = "配方文件";
    private const int NamesVersion = 1;
    private const int BoundVersion = 2;
    private const string NameField = "name";
    private const string ProductNameField = "productName";
    private const string FlowIdField = "flowId";
    private const string PacksField = "parameterPacks";
    private const string StepTimingsField = "stepTimings";
    private const string StagesField = "stages";
    private const string TotalDurationField = "totalDuration";
    private const string IdField = "id";
    private const string StepParamsField = "stepParams";
    private const string PackIdField = "packId";
    private const string DurationField = "duration";
    private const string UnitField = "unit";
    private const string RepeatField = "repeat";
    private const string ItemsField = "items";

    public static byte[] Serialize(BurnInRecipe recipe)
    {
        var nonEmptyTimings = recipe.StepTimings.Where(e => e.Value.Count > 0).OrderBy(e => e.Key).ToArray();
        if (recipe.FlowId is null && (recipe.ParameterPacks.Count > 0 || recipe.Stages.Count > 0 || nonEmptyTimings.Length > 0 || recipe.TotalDuration is not null))
            throw new InvalidDataException("未绑定测试流程的配方不能保存参数包、步骤时长或时序。");

        var version = recipe.FlowId is null ? NamesVersion : BoundVersion;
        return StrictJson.Write(version, writer =>
        {
            writer.WriteString(NameField, recipe.Name);
            writer.WriteString(ProductNameField, recipe.ProductName);
            if (recipe.FlowId is not { } flowId) return;
            writer.WriteString(FlowIdField, flowId.ToString("D"));
            if (recipe.ParameterPacks.Count > 0) WritePacks(writer, recipe.ParameterPacks);
            if (nonEmptyTimings.Length > 0) WriteStepMap(writer, StepTimingsField, nonEmptyTimings);
            if (recipe.TotalDuration is { } total) WriteDuration(writer, TotalDurationField, total);
            if (recipe.Stages.Count > 0) WriteScheduleItems(writer, StagesField, recipe.Stages, 0);
        });
    }

    public static BurnInRecipe Parse(ReadOnlySpan<byte> rawBytes, string fileName)
    {
        using var document = StrictJson.Parse(rawBytes, Label, fileName);
        var root = document.RootElement;
        var version = StrictJson.ReadVersion(root, Label, BoundVersion);
        var fields = version == NamesVersion
            ? StrictJson.Fields(root, Label, NameField, ProductNameField)
            : StrictJson.Fields(root, Label, NameField, ProductNameField, FlowIdField, PacksField, StepTimingsField, TotalDurationField, StagesField);

        var flowId = version == BoundVersion ? fields.Id(FlowIdField) : (Guid?)null;
        IReadOnlyList<RecipeParameterPack> packs = version == BoundVersion && fields.Has(PacksField) ? ReadPacks(fields) : [];
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> stepTimings =
            version == BoundVersion && fields.Has(StepTimingsField)
                ? ReadStepParams(fields.Object(StepTimingsField))
                : new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>();
        var totalDuration = version == BoundVersion && fields.Has(TotalDurationField)
            ? ReadDuration(fields.Object(TotalDurationField))
            : null;
        IReadOnlyList<RecipeScheduleItem> stages = version == BoundVersion && fields.Has(StagesField)
            ? ReadScheduleItems(fields, StagesField, 0)
            : [];
        try
        {
            return new BurnInRecipe(fields.Text(NameField), fields.Text(ProductNameField))
            {
                FlowId = flowId,
                ParameterPacks = packs,
                StepTimings = stepTimings,
                TotalDuration = totalDuration,
                Stages = stages
            };
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    }

    private static void WritePacks(Utf8JsonWriter writer, IReadOnlyList<RecipeParameterPack> packs)
    {
        var seen = new HashSet<Guid>();
        writer.WriteStartArray(PacksField);
        foreach (var pack in packs)
        {
            if (pack.Id == Guid.Empty) throw new InvalidDataException("参数包标识不能为空。");
            if (!seen.Add(pack.Id)) throw new InvalidDataException($"参数包标识“{pack.Id:D}”重复。");
            var name = ValidatePackName(pack.Name);
            writer.WriteStartObject();
            writer.WriteString(IdField, pack.Id.ToString("D"));
            writer.WriteString(NameField, name);
            var nonEmpty = pack.StepParams.Where(e => e.Value.Count > 0).OrderBy(e => e.Key).ToArray();
            if (nonEmpty.Length > 0) WriteStepMap(writer, StepParamsField, nonEmpty);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void WriteStepMap(
        Utf8JsonWriter writer,
        string propertyName,
        KeyValuePair<Guid, IReadOnlyDictionary<string, StepParamValue>>[] entries)
    {
        writer.WriteStartObject(propertyName);
        foreach (var (stepId, values) in entries)
            StepPlanFormat.WriteParamMap(writer, stepId.ToString("D"), values);
        writer.WriteEndObject();
    }

    private static void WriteDuration(Utf8JsonWriter writer, string propertyName, RecipeDuration duration)
    {
        if (!StepParameters.TryConvertDurationSeconds(duration.Duration, duration.Unit, out _))
            throw new InvalidDataException("总测试时长或单位无效。");
        writer.WriteStartObject(propertyName);
        writer.WriteNumber(DurationField, duration.Duration.Number!.Value);
        writer.WriteString(UnitField, duration.Unit);
        writer.WriteEndObject();
    }

    private static void WriteScheduleItems(Utf8JsonWriter writer, string propertyName, IReadOnlyList<RecipeScheduleItem> items, int depth)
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

    private static RecipeParameterPack[] ReadPacks(JsonFields root)
    {
        var seen = new HashSet<Guid>();
        var list = new List<RecipeParameterPack>();
        foreach (var element in root.Items(PacksField))
        {
            var pack = new JsonFields(element, "参数包", IdField, NameField, StepParamsField);
            var id = pack.Id(IdField);
            if (id == Guid.Empty) throw new InvalidDataException("参数包字段“id”不能为空 UUID。");
            if (!seen.Add(id)) throw new InvalidDataException($"参数包包含重复的标识“{id:D}”。");
            var name = ValidatePackName(pack.Text(NameField));
            var stepParams = pack.Has(StepParamsField)
                ? ReadStepParams(pack.Object(StepParamsField))
                : new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>();
            list.Add(new(id, name, stepParams));
        }
        return [.. list];
    }

    private static RecipeDuration ReadDuration(JsonElement element)
    {
        var fields = new JsonFields(element, "总测试时长", DurationField, UnitField);
        var duration = fields.Number(DurationField);
        var unit = fields.Text(UnitField);
        var value = StepParamValue.FromNumber(duration);
        if (!StepParameters.TryConvertDurationSeconds(value, unit, out _))
            throw new InvalidDataException("总测试时长必须为有效正数且单位为 s、min 或 h。");
        return new(value, unit);
    }

    private static RecipeScheduleItem[] ReadScheduleItems(JsonFields owner, string propertyName, int depth)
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
            var repeat = stage.Has(RepeatField) ? stage.Integer(RepeatField) : 1;
            if (repeat < 1) throw new InvalidDataException("时序阶段字段“repeat”必须为正整数。");
            return new RecipeStage(packId, StepParamValue.FromNumber(duration), unit, repeat);
        })];
    }

    private static Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> ReadStepParams(JsonElement element)
    {
        var result = new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>();
        foreach (var property in element.EnumerateObject())
        {
            if (!Guid.TryParseExact(property.Name, "D", out var stepId) || stepId == Guid.Empty)
                throw new InvalidDataException($"步骤参数键“{property.Name}”必须为非空标准 UUID。");
            var map = StepPlanFormat.ReadParamMap(property.Value);
            if (!result.TryAdd(stepId, map))
                throw new InvalidDataException($"步骤参数包含重复的“{property.Name}”键。");
        }
        return result;
    }

    private static string ValidatePackName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("参数包名称不能为空或纯空白。");
        var trimmed = value.Trim();
        if (trimmed.Length > RecipeParameterPack.MaxNameLength)
            throw new InvalidDataException($"参数包名称长度不能超过 {RecipeParameterPack.MaxNameLength} 个字符。");
        if (trimmed.Any(char.IsControl))
            throw new InvalidDataException("参数包名称不能包含换行或控制字符。");
        return trimmed;
    }
}
