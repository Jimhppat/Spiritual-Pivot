using System.Globalization;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Devices;

/// <summary>点位的一个选项，数值是 PLC 中的原始值。</summary>
public sealed record PointPreset(int Value, string Name);

/// <summary>点位的点表，写法如 0=关闭;1=110V，内容不限定。</summary>
public static class PointPresets
{
    /// <summary>32 位数据的高低字顺序未定，暂不支持。</summary>
    public static bool Supports(PointType type) => type is PointType.Bit or PointType.Int16 or PointType.UInt16;

    /// <summary>PLC 中能存的数值范围。</summary>
    internal static (int Min, int Max) RangeOf(PointType type) => type switch
    {
        PointType.Bit => (0, 1),
        PointType.UInt16 => (0, ushort.MaxValue),
        _ => (short.MinValue, short.MaxValue)
    };

    /// <summary>解析点表，分号或换行分隔。</summary>
    /// <returns>错误原因，正确时为空。</returns>
    public static string? TryParse(string? text, PointType type, out IReadOnlyList<PointPreset> presets)
    {
        var parsed = new List<PointPreset>();
        presets = parsed;
        string[] parts = (text ?? "").Replace('＝', '=').Split([';', '；', '\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0 && !Supports(type)) return "浮点和 32 位整数暂不支持点表。";
        var (min, max) = RangeOf(type);
        foreach (var part in parts)
        {
            var fields = part.Split('=', StringSplitOptions.TrimEntries);
            if (fields is not [var number, { Length: > 0 } name] ||
                !int.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
                return $"点表“{part}”格式不对，应类似 1=110V，多个之间用分号隔开。";
            if (value < min || value > max) return $"点表“{part}”的参数应为 {min} 至 {max}。";
            if (parsed.Any(item => item.Value == value)) return $"点表的参数 {value} 重复。";
            if (parsed.Any(item => TopologyTree.NameComparer.Equals(item.Name, name))) return $"点表的名称“{name}”重复。";
            parsed.Add(new(value, name));
        }

        return null;
    }

    /// <summary>把逐行填写的内容合成统一写法，全空的行跳过。</summary>
    /// <exception cref="ArgumentException">缺少内容，或含有分隔用的符号。</exception>
    public static string FromRows(IEnumerable<(string? Value, string? Name)> rows)
    {
        var parts = new List<string>();
        var number = 0;
        foreach (var row in rows)
        {
            number++;
            var (value, name) = (row.Value?.Trim() ?? "", row.Name?.Trim() ?? "");
            if (value.Length == 0 && name.Length == 0) continue;
            if (value.Length == 0) throw new ArgumentException($"点表第 {number} 行缺少预设参数。");
            if (name.Length == 0) throw new ArgumentException($"点表第 {number} 行缺少参数名称。");
            if ((value + name).IndexOfAny(['=', '＝', ';', '；', '\n', '\r']) >= 0)
                throw new ArgumentException($"点表第 {number} 行不能包含等号和分号。");
            parts.Add($"{value}={name}");
        }

        return parts.Count > 0 ? string.Join(';', parts) : throw new ArgumentException("点表没有内容，请至少填写一行。");
    }

    /// <summary>把统一写法拆成逐行内容，不检查范围。</summary>
    public static IEnumerable<(string Value, string Name)> ToRows(string presets) => presets
        .Split(';', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split('=', 2)).Select(fields => (fields[0], fields[^1]));

    /// <summary>已校验点位的全部选项。</summary>
    public static IReadOnlyList<PointPreset> Of(PlcPoint point) => TryParse(point.Presets, point.Type, out var presets) is { } error
        ? throw new InvalidOperationException($"点位 {point.Address} 的{error}") : presets;

    /// <summary>统一写法，存入项目和表格。</summary>
    public static string Format(IEnumerable<PointPreset> presets, string separator = ";") =>
        string.Join(separator, presets.Select(preset => $"{preset.Value.ToString(CultureInfo.InvariantCulture)}={preset.Name}"));
}
