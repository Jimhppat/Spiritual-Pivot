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
    private const string IdField = "id";
    private const string StepParamsField = "stepParams";
    private const string PackIdField = "packId";
    private const string DurationField = "duration";
    private const string UnitField = "unit";

    public static byte[] Serialize(BurnInRecipe recipe)
    {
        var nonEmptyTimings = recipe.StepTimings.Where(e => e.Value.Count > 0).OrderBy(e => e.Key).ToArray();
        if (recipe.FlowId is null && (recipe.ParameterPacks.Count > 0 || recipe.Stages.Count > 0 || nonEmptyTimings.Length > 0))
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
            if (recipe.Stages.Count > 0) WriteStages(writer, recipe.Stages);
        });
    }

    public static BurnInRecipe Parse(ReadOnlySpan<byte> rawBytes, string fileName)
    {
        using var document = StrictJson.Parse(rawBytes, Label, fileName);
        var root = document.RootElement;
        var version = StrictJson.ReadVersion(root, Label, BoundVersion);
        var fields = version == NamesVersion
            ? StrictJson.Fields(root, Label, NameField, ProductNameField)
            : StrictJson.Fields(root, Label, NameField, ProductNameField, FlowIdField, PacksField, StepTimingsField, StagesField);

        var flowId = version == BoundVersion ? fields.Id(FlowIdField) : (Guid?)null;
        IReadOnlyList<RecipeParameterPack> packs = version == BoundVersion && fields.Has(PacksField)
            ? ReadPacks(fields)
            : [];
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>> stepTimings =
            version == BoundVersion && fields.Has(StepTimingsField)
                ? ReadStepParams(fields.Object(StepTimingsField))
                : new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>();
        IReadOnlyList<RecipeStage> stages = version == BoundVersion && fields.Has(StagesField)
            ? ReadStages(fields)
            : [];
        try
        {
            return new BurnInRecipe(fields.Text(NameField), fields.Text(ProductNameField))
            {
                FlowId = flowId,
                ParameterPacks = packs,
                StepTimings = stepTimings,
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

    private static void WriteStages(Utf8JsonWriter writer, IReadOnlyList<RecipeStage> stages)
    {
        writer.WriteStartArray(StagesField);
        foreach (var stage in stages)
        {
            if (stage.PackId == Guid.Empty) throw new InvalidDataException("时序阶段缺少有效的参数包标识。");
            if (!StepParameters.TryConvertDurationSeconds(stage.Duration, stage.Unit, out _))
                throw new InvalidDataException("时序阶段的运行时长或单位无效。");
            writer.WriteStartObject();
            writer.WriteString(PackIdField, stage.PackId.ToString("D"));
            writer.WriteNumber(DurationField, stage.Duration.Number!.Value);
            writer.WriteString(UnitField, stage.Unit);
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

    private static RecipeStage[] ReadStages(JsonFields root) => [.. root.Items(StagesField).Select(element =>
    {
        var stage = new JsonFields(element, "时序阶段", PackIdField, DurationField, UnitField);
        var packId = stage.Id(PackIdField);
        if (packId == Guid.Empty) throw new InvalidDataException("时序阶段字段“packId”不能为空 UUID。");
        var duration = stage.Number(DurationField);
        var unit = stage.Text(UnitField);
        if (string.IsNullOrWhiteSpace(unit) || unit.Any(char.IsControl))
            throw new InvalidDataException("时序阶段字段“unit”不能为空或包含控制字符。");
        return new RecipeStage(packId, StepParamValue.FromNumber(duration), unit);
    })];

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
