using System.Globalization;
using System.Text.Json;
using SpiritualPivot.Kernel.Can;

namespace SpiritualPivot.Persistence;

/// <summary>.canproto v1 只读 JSON 协议文件加载器。</summary>
public static class CanProtocolFormat
{
    public const string Extension = ".canproto";
    public const int CurrentVersion = 1;
    public const int MaxFileBytes = 4 * 1024 * 1024;

    private const string Label = "CAN 协议文件";

    /// <summary>从磁盘读取并严格校验 .canproto 协议定义。</summary>
    public static CanProtocol Load(string filePath)
    {
        var fullPath = FileNames.ValidateFilePath(filePath, Extension, Label);
        if (!File.Exists(fullPath)) throw new FileNotFoundException($"找不到{Label}：{fullPath}", fullPath);
        var bytes = SafeFile.Read(fullPath, Label, MaxFileBytes);
        return Parse(bytes, Path.GetFileName(fullPath));
    }

    /// <summary>解析 UTF-8 协议 JSON，格式或校验失败报错。</summary>
    public static CanProtocol Parse(ReadOnlySpan<byte> rawBytes, string fileName)
    {
        using var document = StrictJson.Parse(rawBytes, Label, fileName);
        var root = document.RootElement;
        StrictJson.ReadVersion(root, Label, CurrentVersion);
        var fields = StrictJson.Fields(root, Label, "name", "messages");
        try
        {
            var name = fields.Text("name");
            var messages = fields.Items("messages").Select(ReadMessage).ToArray();
            return new CanProtocol(name, messages);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    }

    private static CanMessageSpec ReadMessage(JsonElement element)
    {
        var f = new JsonFields(element, "CAN 报文", "name", "id", "extended", "fd", "length", "signals");
        var name = f.Text("name");
        var id = ReadArbitrationId(f.Get("id"));
        var extended = f.Has("extended") && f.Flag("extended");
        var fd = f.Has("fd") && f.Flag("fd");
        var length = f.Integer("length");
        var signals = f.Items("signals").Select(ReadSignal).ToArray();
        return new CanMessageSpec(name, id, length, signals, extended, fd);
    }

    private static CanSignalSpec ReadSignal(JsonElement element)
    {
        var f = new JsonFields(element, "CAN 信号",
            "name", "startBit", "bitLength", "byteOrder", "valueType",
            "scale", "offset", "min", "max", "unit", "valueTable");
        var byteOrder = f.Has("byteOrder") ? ParseByteOrder(f.Text("byteOrder")) : CanByteOrder.Intel;
        var valueType = f.Has("valueType") ? ParseValueType(f.Text("valueType")) : CanSignalValueType.Unsigned;
        var scale = f.Has("scale") ? f.Number("scale") : 1.0;
        var offset = f.Has("offset") ? f.Number("offset") : 0.0;
        double? min = f.Has("min") ? f.Number("min") : null;
        double? max = f.Has("max") ? f.Number("max") : null;
        var unit = f.Has("unit") ? f.Text("unit") : "";
        var valueTable = f.Has("valueTable") ? ReadValueTable(f.Object("valueTable")) : null;

        return new CanSignalSpec(
            f.Text("name"), f.Integer("startBit"), f.Integer("bitLength"),
            byteOrder, valueType, scale, offset, min, max, unit, valueTable);
    }

    private static uint ReadArbitrationId(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetUInt32(out var numeric))
            return numeric;
        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString()!.Trim();
            if ((text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                && uint.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex))
                return hex;
        }
        throw new InvalidDataException("CAN 报文字段“id”必须为非负整数或“0x...”十六进制字符串。");
    }

    private static CanByteOrder ParseByteOrder(string text) => text.Trim().ToLowerInvariant() switch
    {
        "intel" => CanByteOrder.Intel,
        "motorola" => CanByteOrder.Motorola,
        _ => throw new InvalidDataException($"CAN 信号不支持的字节序“{text}”。")
    };

    private static CanSignalValueType ParseValueType(string text) => text.Trim().ToLowerInvariant() switch
    {
        "unsigned" => CanSignalValueType.Unsigned,
        "signed" => CanSignalValueType.Signed,
        "float32" => CanSignalValueType.Float32,
        "float64" => CanSignalValueType.Float64,
        _ => throw new InvalidDataException($"CAN 信号不支持的值类型“{text}”。")
    };

    private static IReadOnlyDictionary<long, string> ReadValueTable(JsonElement element)
    {
        var table = new Dictionary<long, string>();
        foreach (var prop in element.EnumerateObject())
        {
            if (!long.TryParse(prop.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var key))
                throw new InvalidDataException($"CAN 信号枚举表键“{prop.Name}”必须为整数。");
            if (prop.Value.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"CAN 信号枚举表项“{prop.Name}”的值必须为字符串。");
            if (!table.TryAdd(key, prop.Value.GetString()!))
                throw new InvalidDataException($"CAN 信号枚举表包含重复键“{prop.Name}”。");
        }
        return table;
    }
}
