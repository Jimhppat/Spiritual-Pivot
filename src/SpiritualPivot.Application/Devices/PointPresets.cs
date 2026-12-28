using System.Globalization;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Devices;

/// <summary>点位的一个选项，数值是 PLC 中的原始值。</summary>
public sealed record PointPreset(int Value, string Name);

/// <summary>点位的点表，写法如 0=关闭;1=110V，内容不限定。</summary>
public static class PointPresets
{
    private const string Off = "OFF", On = "ON";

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
    public static string? TryParse(string? text, PointType type, out PresetTable table)
    {
        table = PresetTable.Empty;
        string[] parts = (text ?? "").Replace('＝', '=').Split([';', '；', '\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0 && !Supports(type)) return "浮点和 32 位整数暂不支持点表。";
        var (min, max) = RangeOf(type);
        var parsed = new List<PointPreset>();
        PointPreset? off = null, on = null;
        foreach (var part in parts)
        {
            var fields = part.Split('=', StringSplitOptions.TrimEntries);
            var (state, number) = SplitState(fields[0]);
            if (fields is not [_, { Length: > 0 } name] || !(state.Length == 0 || IsOff(state) || IsOn(state)) ||
                !int.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
                return $"点表“{part}”格式不对，应类似 1=110V，多个之间用分号隔开。";
            if (value < min || value > max) return $"点表“{part}”的参数应为 {min} 至 {max}。";
            if (parsed.Any(item => item.Value == value)) return $"点表的参数 {value} 重复。";
            if (parsed.Any(item => TopologyTree.NameComparer.Equals(item.Name, name))) return $"点表的名称“{name}”重复。";
            var preset = new PointPreset(value, name);
            parsed.Add(preset);
            if (IsOff(state)) off = preset;
            else if (IsOn(state)) on = preset;
        }

        if ((off ?? on) is not null && (off is null || on is null || parsed.Count != 2))
            return "开关量只能有 OFF 和 ON 两项，应类似 OFF:0=关闭;ON:1=打开。";
        if (off is null && parsed.Count == 2)
            (off, on) = (parsed.Find(item => IsOff(item.Name)), parsed.Find(item => IsOn(item.Name)));
        if (off is null || on is null) table = new(parsed, null);
        else if (IsOn(off.Name) || IsOff(on.Name)) return "OFF 和 ON 的名称不能对调。";
        else table = new(parsed, (off, on));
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
            if (HasSeparator(value + name))
                throw new ArgumentException($"点表第 {number} 行不能包含等号和分号。");
            parts.Add($"{value}={name}");
        }

        return parts.Count > 0 ? string.Join(';', parts) : throw new ArgumentException("点表没有内容，请至少填写一行。");
    }

    /// <summary>合成开关量的点表，名称不填时为 OFF 和 ON。</summary>
    /// <exception cref="ArgumentException">触发值不对或相同，或名称不能用。</exception>
    public static string FromSwitch((string? Value, string? Name) off, (string? Value, string? Name) on, PointType type)
    {
        var (offValue, onValue) = (Trigger(Off, off.Value, type), Trigger(On, on.Value, type));
        if (offValue == onValue) throw new ArgumentException("OFF 和 ON 的触发值不能相同。");
        var text = $"{Off}:{offValue}={NameOr(off.Name, Off)};{On}:{onValue}={NameOr(on.Name, On)}";
        return TryParse(text, type, out var table) is { } error ? throw new ArgumentException(error) : table.Text;
    }

    /// <summary>已校验点位的全部选项。</summary>
    public static IReadOnlyList<PointPreset> Of(PlcPoint point) => TableOf(point).Options;

    /// <summary>已校验点位的点表。</summary>
    public static PresetTable TableOf(PlcPoint point) => TryParse(point.Presets, point.Type, out var table) is { } error
        ? throw new InvalidOperationException($"点位 {point.Address} 的{error}") : table;

    /// <summary>逐项写出，不含开关量的状态。</summary>
    public static string Format(IEnumerable<PointPreset> presets, string separator = ";") =>
        string.Join(separator, presets.Select(preset => $"{preset.Value.ToString(CultureInfo.InvariantCulture)}={preset.Name}"));

    internal static bool IsOff(string text) => text.Equals(Off, StringComparison.OrdinalIgnoreCase);

    internal static bool IsOn(string text) => text.Equals(On, StringComparison.OrdinalIgnoreCase);

    // 开关量改过名称时，参数前面写明状态，如 ON:1。
    private static (string State, string Number) SplitState(string text) => text.IndexOfAny([':', '：']) is >= 0 and var index
        ? (text[..index].TrimEnd(), text[(index + 1)..].TrimStart()) : ("", text);

    private static bool HasSeparator(string text) => text.IndexOfAny(['=', '＝', ';', '；', '\n', '\r']) >= 0;

    private static string NameOr(string? text, string state) => text?.Trim() is not { Length: > 0 } name ? state
        : HasSeparator(name) ? throw new ArgumentException($"{state} 的名称不能包含等号和分号。") : name;

    private static int Trigger(string name, string? text, PointType type)
    {
        var (min, max) = RangeOf(type);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max
            ? value : throw new ArgumentException($"{name} 的触发值应为 {min} 至 {max} 的整数。");
    }
}
