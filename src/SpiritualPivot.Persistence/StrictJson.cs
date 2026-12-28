using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SpiritualPivot.Persistence;

/// <summary>JSON 文件读写：允许注释和尾随逗号，其余从严。</summary>
internal static class StrictJson
{
    private const string VersionField = "version";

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

    /// <summary>写出一个带版本号的根对象，中文原样可读。</summary>
    public static byte[] Write(int version, Action<Utf8JsonWriter> writeFields)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber(VersionField, version);
            writeFields(writer);
            writer.WriteEndObject();
        }

        buffer.GetSpan(1)[0] = (byte)'\n';
        buffer.Advance(1);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>解析出根对象，编码或语法有错时说明原因。</summary>
    /// <param name="label">出错时怎么称呼这个文件，如“配方文件”。</param>
    public static JsonDocument Parse(ReadOnlySpan<byte> rawBytes, string label, string fileName)
    {
        var content = StripBom(rawBytes, label, fileName);
        if (content.IsEmpty) throw new InvalidDataException($"{label}内容为空：{fileName}。");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(content.ToArray(), ReaderOptions);
        }
        catch (JsonException ex)
        {
            var line = ex.LineNumber is { } number ? $"（第 {number + 1} 行）" : "";
            throw new InvalidDataException($"{label} JSON 语法错误{line}：{fileName}。", ex);
        }

        if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
        document.Dispose();
        throw new InvalidDataException($"{label}根节点必须为 JSON 对象：{fileName}。");
    }

    /// <summary>先认版本，更新的版本会有这里不认识的字段。</summary>
    public static int ReadVersion(JsonElement root, string label, int supported)
    {
        if (!root.TryGetProperty(VersionField, out var element)) throw new InvalidDataException($"{label}缺少“{VersionField}”字段。");
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var version))
            throw new InvalidDataException($"{label}字段“{VersionField}”必须为整数。");
        if (version < 1) throw new InvalidDataException($"{label}版本 {version} 无效。");
        if (version > supported)
            throw new InvalidDataException($"{label}版本 {version} 高于当前支持的版本 {supported}，请升级软件。");
        return version;
    }

    /// <summary>根对象允许的字段，都要算上版本号。</summary>
    public static JsonFields Fields(JsonElement root, string label, params string[] allowed) => new(root, label, [VersionField, .. allowed]);

    private static ReadOnlySpan<byte> StripBom(ReadOnlySpan<byte> bytes, string label, string fileName)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return bytes[3..];
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
            throw new InvalidDataException($"{label}必须使用 UTF-8 编码：{fileName}。");
        return bytes;
    }
}
