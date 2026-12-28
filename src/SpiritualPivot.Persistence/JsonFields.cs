using System.Text.Json;

namespace SpiritualPivot.Persistence;

/// <summary>严格读取一个 JSON 对象，拒绝多余和重复的字段。</summary>
internal sealed class JsonFields
{
    private readonly Dictionary<string, JsonElement> _values = [];
    private readonly string _owner;

    /// <param name="owner">出错时说明是哪一部分，如“步骤”。</param>
    /// <param name="allowed">允许的字段。</param>
    public JsonFields(JsonElement element, string owner, params string[] allowed)
    {
        _owner = owner;
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"{owner}必须为 JSON 对象。");
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name)) throw new InvalidDataException($"{owner}包含未知字段“{property.Name}”。");
            if (!_values.TryAdd(property.Name, property.Value)) throw new InvalidDataException($"{owner}包含重复的“{property.Name}”字段。");
        }
    }

    public bool Has(string name) => _values.ContainsKey(name);

    public JsonElement Get(string name) => _values.TryGetValue(name, out var value) ? value
        : throw new InvalidDataException($"{_owner}缺少“{name}”字段。");

    public string Text(string name) => Get(name) is { ValueKind: JsonValueKind.String } value ? value.GetString()!
        : throw new InvalidDataException($"{_owner}字段“{name}”必须为字符串。");

    public Guid Id(string name) => Guid.TryParseExact(Text(name), "D", out var id) ? id
        : throw new InvalidDataException($"{_owner}字段“{name}”必须为标准 UUID。");

    public int Integer(string name) => Get(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number
        : throw new InvalidDataException($"{_owner}字段“{name}”必须为整数。");

    public double Number(string name) => Get(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number) && double.IsFinite(number) ? number
        : throw new InvalidDataException($"{_owner}字段“{name}”必须为有限数值。");

    public JsonElement Object(string name) => Get(name) is { ValueKind: JsonValueKind.Object } value ? value
        : throw new InvalidDataException($"{_owner}字段“{name}”必须为 JSON 对象。");

    public bool Flag(string name) => Get(name).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new InvalidDataException($"{_owner}字段“{name}”必须为 true 或 false。")
    };

    public IEnumerable<JsonElement> Items(string name) => Get(name) is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray()
        : throw new InvalidDataException($"{_owner}字段“{name}”必须为数组。");
}
