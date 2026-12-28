using System.Globalization;
using System.Text.RegularExpressions;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Devices;

/// <summary>把复制的点位粘贴成新点位，编号和名称自动顺延。</summary>
public static partial class PointCopy
{
    /// <param name="table">目标 PLC 已有的点位。</param>
    /// <param name="canWrite">跟随粘贴到的表。</param>
    /// <exception cref="ArgumentException">型号不支持，或没有空闲编号。</exception>
    public static IReadOnlyList<PlcPoint> Paste(IEnumerable<PlcPoint> copied, IReadOnlyList<PlcPoint> table,
        Guid deviceId, IReadOnlyList<PointArea> areas, bool canWrite)
    {
        var all = table.ToList();
        var names = table.Select(point => point.Name).ToHashSet(TopologyTree.NameComparer);
        foreach (var source in copied)
        {
            if (PointTable.Misfit(source, areas) is { } reason) throw new ArgumentException(reason);
            var point = source with
            {
                DeviceId = deviceId, CanWrite = canWrite, Name = FreeName(source.Name, names),
                Step = areas.First(area => area.Name == source.Area).Step,
                // 只读的点位不能有功能。
                Function = canWrite ? source.Function : PointFunction.None,
                PointId = source.PointId.HasValue ? Guid.CreateVersion7() : null,
                NodeId = null, ControlGroupId = null, ZoneId = null, Role = PointRole.None
            };
            if (all.Any(point.Overlaps)) point = point with { Number = FreeNumber(all, source, areas) };
            names.Add(point.Name);
            all.Add(point);
        }

        return all[table.Count..].AsReadOnly();
    }

    private static int FreeNumber(IReadOnlyList<PlcPoint> points, PlcPoint source, IReadOnlyList<PointArea> areas)
    {
        var address = PointTable.NextAddress(points, source, areas);
        if (address.Length == 0) throw new ArgumentException($"{source.Address} 之后没有空闲的编号。");
        return int.Parse(address.AsSpan(source.Area.Length), CultureInfo.InvariantCulture);
    }

    // 名称里的序号加一，没有序号时在末尾加上 2。
    private static string FreeName(string name, HashSet<string> used)
    {
        var match = Sequence().Match(name);
        var hasNumber = long.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number < int.MaxValue;
        var (head, tail) = hasNumber ? (name[..match.Index], name[(match.Index + match.Length)..]) : (name, "");
        var format = hasNumber ? $"D{match.Length}" : "D1";
        if (!hasNumber) number = 1;
        for (var next = name; ; next = $"{head}{(++number).ToString(format, CultureInfo.InvariantCulture)}{tail}")
        {
            if (!used.Contains(next)) return next;
        }
    }

    // 取最后一个数字，跳过 220V、25℃ 这类带单位的。
    [GeneratedRegex("(?<![0-9.])[0-9]+(?![0-9A-Za-z℃%.])", RegexOptions.RightToLeft)]
    private static partial Regex Sequence();
}
