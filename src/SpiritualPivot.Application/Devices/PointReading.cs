using System.Globalization;

namespace SpiritualPivot.Application.Devices;

/// <summary>一次请求读取的连续点位，Count 是个数，不是编号差。</summary>
public sealed record PointBlock(PointArea Area, int Start, int Count, IReadOnlyList<PlcPoint> Points);

/// <summary>按点位表安排读取，并把原始值换算成实际值。</summary>
public static class PointReading
{
    // 隔得近的点位合成一次读取，比分开请求快。
    private const int MaxGap = 16;

    /// <summary>把点位合并成尽量少的请求，不适用于驱动的点位跳过。</summary>
    public static IReadOnlyList<PointBlock> Plan(IEnumerable<PlcPoint> points, IReadOnlyList<PointArea> areas, int maxCount)
    {
        var blocks = new List<PointBlock>();
        foreach (var group in points.Where(point => PointTable.Misfit(point, areas) is null).GroupBy(point => point.Area))
        {
            var area = areas.First(item => item.Name == group.Key);
            var current = new List<PlcPoint>();
            foreach (var point in group.OrderBy(point => point.Number))
            {
                if (current.Count > 0 && (point.Number - End(area, current) > MaxGap * area.Step ||
                    point.Number + point.Length * area.Step - current[0].Number > maxCount * area.Step))
                {
                    blocks.Add(Block(area, current));
                    current = [];
                }
                current.Add(point);
            }
            blocks.Add(Block(area, current));
        }

        return blocks;
    }

    /// <summary>界面显示的实际值，配置了点表时显示名称。</summary>
    /// <param name="raw">该点位的原始值，位点位为 0 或 1。</param>
    public static string TextOf(PlcPoint point, ReadOnlySpan<ushort> raw)
    {
        if (point.Presets.Length == 0) return NumberOf(point, raw);
        int value = point.Type == PointType.Int16 ? (short)raw[0] : raw[0];
        return PointPresets.Of(point).FirstOrDefault(preset => preset.Value == value)?.Name ?? $"{value}（未定义）";
    }

    private static string NumberOf(PlcPoint point, ReadOnlySpan<ushort> raw) => point.Type switch
    {
        PointType.Bit => raw[0] == 0 ? "OFF" : "ON",
        PointType.Int16 => ((short)raw[0] * point.Scale).ToString(CultureInfo.InvariantCulture),
        PointType.UInt16 => (raw[0] * point.Scale).ToString(CultureInfo.InvariantCulture),
        // 高低字顺序未定，只显示原始值，不猜测。
        _ => $"0x{raw[0]:X4} {raw[1]:X4}"
    };

    private static int End(PointArea area, List<PlcPoint> points) => points[^1].Number + points[^1].Length * area.Step;

    private static PointBlock Block(PointArea area, List<PlcPoint> points) =>
        new(area, points[0].Number, (End(area, points) - points[0].Number) / area.Step, points.AsReadOnly());
}
