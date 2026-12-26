using System.Text.Json;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Persistence;

/// <summary>.burnin 配方 JSON 序列化与严格结构校验（支持 v1/v2 兼容读取，写出 v1/v3）。</summary>
internal static class BurnInRecipeFormat
{
    private const string Label = "配方文件";
    private const int NamesVersion = 1;
    private const int LegacyBoundVersion = 2;
    private const int CurrentVersion = 3;
    private const string NameField = "name";
    private const string ProductNameField = "productName";
    private const string FlowIdField = "flowId";
    private const string PacksField = "parameterPacks";
    private const string StepTimingsField = "stepTimings";
    private const string IdField = "id";
    private const string StepParamsField = "stepParams";

    public static byte[] Serialize(BurnInRecipe recipe)
    {
        if (recipe.FlowId is null && (recipe.ParameterPacks.Count > 0 || recipe.ScheduleGroups.Count > 0 || recipe.TotalDuration is not null))
            throw new InvalidDataException("未绑定测试流程的配方不能保存参数包或时序组。");

        var version = recipe.FlowId is null ? NamesVersion : CurrentVersion;
        return StrictJson.Write(version, writer =>
        {
            writer.WriteString(NameField, recipe.Name);
            writer.WriteString(ProductNameField, recipe.ProductName);
            if (recipe.FlowId is not { } flowId) return;
            writer.WriteString(FlowIdField, flowId.ToString("D"));
            if (recipe.ParameterPacks.Count > 0) WritePacks(writer, recipe.ParameterPacks);
            if (recipe.TotalDuration is { } total) ScheduleJson.WriteDuration(writer, ScheduleJson.TotalDurationField, total, "总测试时长");
            if (recipe.ScheduleGroups.Count > 0) ScheduleJson.WriteGroups(writer, recipe.ScheduleGroups);
        });
    }

    public static BurnInRecipe Parse(ReadOnlySpan<byte> rawBytes, string fileName)
    {
        using var document = StrictJson.Parse(rawBytes, Label, fileName);
        var root = document.RootElement;
        var version = StrictJson.ReadVersion(root, Label, CurrentVersion);
        var fields = version switch
        {
            NamesVersion => StrictJson.Fields(root, Label, NameField, ProductNameField),
            LegacyBoundVersion => StrictJson.Fields(root, Label, NameField, ProductNameField, FlowIdField, PacksField, StepTimingsField, ScheduleJson.TotalDurationField, ScheduleJson.StagesField),
            _ => StrictJson.Fields(root, Label, NameField, ProductNameField, FlowIdField, PacksField, ScheduleJson.TotalDurationField, ScheduleJson.ScheduleGroupsField)
        };

        var flowId = version >= LegacyBoundVersion ? fields.Id(FlowIdField) : (Guid?)null;
        IReadOnlyList<RecipeParameterPack> packs = version >= LegacyBoundVersion && fields.Has(PacksField) ? ReadPacks(fields) : [];
        if (version == LegacyBoundVersion && fields.Has(StepTimingsField))
            _ = ReadStepParams(fields.Object(StepTimingsField));
        var totalDuration = version >= LegacyBoundVersion && fields.Has(ScheduleJson.TotalDurationField)
            ? ScheduleJson.ReadDuration(fields.Object(ScheduleJson.TotalDurationField), "总测试时长")
            : null;
        IReadOnlyList<RecipeScheduleGroup> groups = ReadGroupsForVersion(version, fields);

        try
        {
            return new BurnInRecipe(fields.Text(NameField), fields.Text(ProductNameField))
            {
                FlowId = flowId,
                ParameterPacks = packs,
                TotalDuration = totalDuration,
                ScheduleGroups = groups
            };
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    }

    private static IReadOnlyList<RecipeScheduleGroup> ReadGroupsForVersion(int version, JsonFields fields)
    {
        if (version == CurrentVersion && fields.Has(ScheduleJson.ScheduleGroupsField))
            return ScheduleJson.ReadGroups(fields);
        if (version == LegacyBoundVersion && fields.Has(ScheduleJson.StagesField))
        {
            var legacyStages = ScheduleJson.ReadScheduleItems(fields, ScheduleJson.StagesField, 0);
            return legacyStages.Length > 0
                ? [new RecipeScheduleGroup(Guid.CreateVersion7(), "时序组 1", legacyStages)]
                : [];
        }
        return [];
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
            if (nonEmpty.Length > 0)
            {
                writer.WriteStartObject(StepParamsField);
                foreach (var (stepId, values) in nonEmpty)
                    StepPlanFormat.WriteParamMap(writer, stepId.ToString("D"), values);
                writer.WriteEndObject();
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
