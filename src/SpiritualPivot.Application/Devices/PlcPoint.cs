using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Devices;

/// <summary>PLC 的一个点位区，如 D、M，编号从 0 开始。</summary>
public sealed record PointArea(string Name, bool IsBit, int Count);

/// <summary>点位的数据类型，名称写入项目文件。</summary>
public enum PointType { Bit, Int16, UInt16, Int32, Float }

/// <summary>点表中的一个点位，属于一台 PLC。</summary>
/// <param name="Scale">倍数，实际值等于 PLC 中的值乘以它。</param>
/// <param name="Presets">可选的数值与名称，写法见 PointPresets。</param>
public sealed record PlcPoint(
    Guid DeviceId, string Area, int Number, string Name, PointType Type, bool CanWrite, string Note, decimal Scale = 1,
    string Presets = "")
{
    public string Address => $"{Area}{Number}";

    /// <summary>开关量和配置了点表的点位直接对应名称，没有倍数。</summary>
    public bool HasScale => Type != PointType.Bit && Presets.Length == 0;

    /// <summary>占用几个连续编号。</summary>
    public int Length => Type is PointType.Int32 or PointType.Float ? 2 : 1;

    /// <summary>两个点位占用了同样的编号。</summary>
    public bool Overlaps(PlcPoint other) =>
        Area == other.Area && Number < (long)other.Number + other.Length && other.Number < (long)Number + Length;

    /// <summary>校验归属、重名和占用，不要求有驱动。</summary>
    public static void Validate(IEnumerable<PlcPoint> points, IEnumerable<DeviceDefinition> devices)
    {
        var tables = devices.ToDictionary(device => device.Id, device => (device.Name, Used: new PointOccupancy()));
        foreach (var point in points)
        {
            if (!tables.TryGetValue(point.DeviceId, out var table))
                throw new InvalidOperationException($"点位 {point.Address} 所属的模块不存在。");
            if (string.IsNullOrWhiteSpace(point.Area) || point.Number < 0 || !Enum.IsDefined(point.Type))
                throw new InvalidOperationException($"模块“{table.Name}”的点位 {point.Address} 无效。");
            if (string.IsNullOrWhiteSpace(point.Name))
                throw new InvalidOperationException($"模块“{table.Name}”的点位 {point.Address} 没有名称。");
            if (point.Scale <= 0 || point is { HasScale: false, Scale: not 1 })
                throw new InvalidOperationException($"模块“{table.Name}”的点位 {point.Address} 倍数无效。");
            if (PointPresets.TryParse(point.Presets, point.Type, out _) is { } error)
                throw new InvalidOperationException($"模块“{table.Name}”的点位 {point.Address} {error}");
            if (table.Used.Add(point) is { } conflict)
                throw new InvalidOperationException($"模块“{table.Name}”的{conflict}");
        }
    }
}

/// <summary>一台 PLC 已占用的编号和名称。</summary>
internal sealed class PointOccupancy
{
    private readonly Dictionary<(string Area, long Number), PlcPoint> _numbers = [];
    private readonly Dictionary<string, PlcPoint> _names = new(TopologyTree.NameComparer);

    /// <summary>登记点位，有冲突时返回原因且不登记。</summary>
    public string? Add(PlcPoint point)
    {
        for (var i = 0; i < point.Length; i++)
        {
            if (!_numbers.TryGetValue((point.Area, (long)point.Number + i), out var other)) continue;
            return other.Number == point.Number ? $"点位 {point.Address} 重复，已用于“{other.Name}”。"
                : $"点位 {point.Address} 与 {other.Address}“{other.Name}”重叠，32 位数据占两个编号。";
        }

        if (_names.TryGetValue(point.Name, out var same)) return $"名称“{point.Name}”已被点位 {same.Address} 使用。";
        for (var i = 0; i < point.Length; i++) _numbers.Add((point.Area, (long)point.Number + i), point);
        _names.Add(point.Name, point);
        return null;
    }
}
