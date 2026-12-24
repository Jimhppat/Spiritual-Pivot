using System.Globalization;

namespace SpiritualPivot.Application.Devices;

/// <summary>按点位表决定一个点位可以下发什么。</summary>
public static class PointControl
{
    private static readonly PointPreset[] Switch = [new(1, "ON"), new(0, "OFF")];

    /// <summary>32 位数据的高低字顺序未定，暂不能下发。</summary>
    public static bool Supports(PlcPoint point) => point.CanWrite && PointPresets.Supports(point.Type);

    /// <summary>可选的内容，为空时需要输入实际值。</summary>
    public static IReadOnlyList<PointPreset> OptionsOf(PlcPoint point) =>
        point.Presets.Length > 0 ? PointPresets.Of(point) : point.Type == PointType.Bit ? Switch : [];

    /// <summary>把输入的实际值除以倍数，取最接近的 PLC 数值。</summary>
    /// <exception cref="ArgumentException">不是数字或超出范围。</exception>
    public static PointPreset FromNumber(PlcPoint point, string? text)
    {
        var (min, max) = PointPresets.RangeOf(point.Type);
        if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ||
            number < min * point.Scale || number > max * point.Scale)
            throw new ArgumentException($"应为 {RangeText(point)} 的数字。");
        return Command(point, (int)Math.Round(number / point.Scale, MidpointRounding.AwayFromZero));
    }

    /// <summary>把选项名称或实际值转成下发内容。</summary>
    /// <exception cref="ArgumentException">没有这个选项，或数值不对。</exception>
    public static PointPreset FromText(PlcPoint point, string text) =>
        OptionsOf(point) is not { Count: > 0 } options ? FromNumber(point, text)
            : options.FirstOrDefault(option => option.Name == text)
                ?? throw new ArgumentException($"应为 {string.Join("、", options.Select(option => option.Name))}。");

    /// <summary>可以输入的实际值范围。</summary>
    public static string RangeText(PlcPoint point)
    {
        var (min, max) = PointPresets.RangeOf(point.Type);
        return string.Create(CultureInfo.InvariantCulture, $"{min * point.Scale} 至 {max * point.Scale}");
    }

    /// <summary>点位表允许下发这个内容。</summary>
    public static bool Allows(PlcPoint point, PointPreset command)
    {
        if (!Supports(point)) return false;
        if (OptionsOf(point) is { Count: > 0 } options) return options.Contains(command);
        var (min, max) = PointPresets.RangeOf(point.Type);
        return command.Value >= min && command.Value <= max && command == Command(point, command.Value);
    }

    // 名称与读回时显示的一致，便于核对。
    private static PointPreset Command(PlcPoint point, int value) => new(value, PointReading.TextOf(point, [unchecked((ushort)value)]));
}
