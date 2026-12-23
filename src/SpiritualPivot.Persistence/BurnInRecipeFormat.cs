using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using SpiritualPivot.Kernel.Recipes;

namespace SpiritualPivot.Persistence;

/// <summary>.burnin 配方 JSON 序列化与严格结构校验。</summary>
internal static class BurnInRecipeFormat
{
    public const int CurrentVersion = 1;
    private const string VersionField = "version";
    private const string NameField = "name";
    private const string ProductNameField = "productName";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonDocumentOptions ReaderOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    public static byte[] Serialize(BurnInRecipe recipe)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber(VersionField, CurrentVersion);
            writer.WriteString(NameField, recipe.Name);
            writer.WriteString(ProductNameField, recipe.ProductName);
            writer.WriteEndObject();
        }

        buffer.GetSpan(1)[0] = (byte)'\n';
        buffer.Advance(1);
        return buffer.WrittenSpan.ToArray();
    }

    public static BurnInRecipe Parse(ReadOnlySpan<byte> rawBytes, string fileName)
    {
        var content = StripBomAndValidateEncoding(rawBytes, fileName);
        if (content.IsEmpty) throw new InvalidDataException($"配方文件内容为空：{fileName}。");

        using var document = ParseJson(content, fileName);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"配方文件根节点必须为 JSON 对象：{fileName}。");

        return ReadRecipeObject(document.RootElement);
    }

    private static ReadOnlySpan<byte> StripBomAndValidateEncoding(ReadOnlySpan<byte> bytes, string fileName)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return bytes[3..];
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
            throw new InvalidDataException($"配方文件必须使用 UTF-8 编码：{fileName}。");
        return bytes;
    }

    private static JsonDocument ParseJson(ReadOnlySpan<byte> content, string fileName)
    {
        var buffer = content.ToArray();
        try
        {
            return JsonDocument.Parse(buffer, ReaderOptions);
        }
        catch (JsonException ex)
        {
            var line = ex.LineNumber is { } ln ? $"（第 {ln + 1} 行）" : "";
            throw new InvalidDataException($"配方文件 JSON 语法错误{line}：{fileName}。", ex);
        }
    }

    private static BurnInRecipe ReadRecipeObject(JsonElement root)
    {
        int? version = null;
        string? name = null;
        string? productName = null;

        foreach (var property in root.EnumerateObject())
        {
            if (property.NameEquals(VersionField)) version = ReadVersion(property.Value, version);
            else if (property.NameEquals(NameField)) name = ReadString(property.Value, name, NameField);
            else if (property.NameEquals(ProductNameField)) productName = ReadString(property.Value, productName, ProductNameField);
            else throw new InvalidDataException($"配方文件包含未知字段“{property.Name}”。");
        }

        if (version is null) throw new InvalidDataException($"配方文件缺少“{VersionField}”字段。");
        if (name is null) throw new InvalidDataException($"配方文件缺少“{NameField}”字段。");
        if (productName is null) throw new InvalidDataException($"配方文件缺少“{ProductNameField}”字段。");

        try
        {
            return new BurnInRecipe(name, productName);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    }

    private static int ReadVersion(JsonElement element, int? existing)
    {
        if (existing is not null) throw new InvalidDataException($"配方文件包含重复的“{VersionField}”字段。");
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var version))
            throw new InvalidDataException($"配方文件字段“{VersionField}”必须为整数。");
        if (version < 1) throw new InvalidDataException($"配方文件版本 {version} 无效。");
        if (version > CurrentVersion)
            throw new InvalidDataException($"配方文件版本 {version} 高于当前支持的版本 {CurrentVersion}，请升级软件。");
        return version;
    }

    private static string ReadString(JsonElement element, string? existing, string fieldName)
    {
        if (existing is not null) throw new InvalidDataException($"配方文件包含重复的“{fieldName}”字段。");
        if (element.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"配方文件字段“{fieldName}”必须为字符串。");
        return element.GetString()!;
    }
}
