using System.Globalization;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Devices;

/// <summary>表格中未经校验的一行。</summary>
/// <param name="Number">表格行号，用于报错。</param>
/// <param name="Function">表格没有功能列时为 null。</param>
public sealed record PointRow(int Number, string Address, string Name, string Type, string Access, string Note,
    string Scale = "", string Presets = "", string? Function = null)
{
    public string Identity { get; init; } = "";
    public PointOwner? Owner { get; init; }
    public PointRole Role { get; init; }
}

/// <summary>解析结果，有错误时不应使用点位。</summary>
public sealed record PointTableResult(IReadOnlyList<PlcPoint> Points, IReadOnlyList<string> Errors);

/// <summary>点表的文字写法与校验规则。</summary>
public static class PointTable
{
    public const string ReadOnly = "只读";
    public const string ReadWrite = "读写";

    /// <summary>数据类型在表格和界面上的写法。</summary>
    public static IReadOnlyList<(PointType Type, string Text)> Types { get; } =
    [
        (PointType.Bit, "位"), (PointType.Int16, "16位整数"), (PointType.UInt16, "16位无符号整数"),
        (PointType.Int32, "32位整数"), (PointType.Float, "浮点")
    ];

    public static string TextOf(PointType type) => Types.First(item => item.Type == type).Text;
    public static string AccessOf(PlcPoint point) => point.CanWrite ? ReadWrite : ReadOnly;

    public static PointRow RowOf(PlcPoint point) =>
        new(0, point.Address, point.Name, TextOf(point.Type), AccessOf(point), point.Note, ScaleOf(point), point.Presets,
            PointFunctions.TextOf(point.Function))
        {
            Identity = point.PointId?.ToString("D") ?? "", Owner = point.Owner, Role = point.Role
        };

    /// <summary>倍数的文字，没有倍数时为空。</summary>
    public static string ScaleOf(PlcPoint point) => !point.HasScale ? ""
        : point.Scale.ToString("0.############################", CultureInfo.InvariantCulture);

    /// <summary>解析倍数，不填为 1。</summary>
    public static bool TryParseScale(string? text, out decimal scale)
    {
        scale = 1;
        return string.IsNullOrWhiteSpace(text) ||
            decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out scale) && scale > 0;
    }

    /// <summary>逐行校验并收集全部错误。</summary>
    public static PointTableResult Parse(Guid deviceId, IEnumerable<PointRow> rows, IReadOnlyList<PointArea> areas)
    {
        var points = new List<PlcPoint>();
        var errors = new List<string>();
        var used = new PointOccupancy();
        var identities = new HashSet<Guid>();
        foreach (var row in rows)
        {
            var reasons = new List<string>();
            var point = ParseRow(deviceId, row, areas, reasons);
            if (point?.PointId is Guid id && !identities.Add(id)) reasons.Add("点位标识重复。");
            if (point is not null && (Misfit(point, areas) ?? used.Add(point)) is { } reason) reasons.Add(reason);
            if (reasons.Count > 0) errors.Add($"第 {row.Number} 行：{string.Concat(reasons)}");
            else points.Add(point!);
        }

        return new(points.AsReadOnly(), errors.AsReadOnly());
    }

    /// <summary>解析手工填写的一个点位，不检查与其他点位的冲突。</summary>
    public static PlcPoint ParseOne(Guid deviceId, PointRow row, IReadOnlyList<PointArea> areas)
    {
        var reasons = new List<string>();
        var point = ParseRow(deviceId, row, areas, reasons);
        if (point is not null && Misfit(point, areas) is { } reason) reasons.Add(reason);
        return reasons.Count == 0 ? point! : throw new ArgumentException(string.Concat(reasons));
    }

    /// <summary>参照点位之后的第一个空闲点位，没有时返回空。</summary>
    public static string NextAddress(IReadOnlyList<PlcPoint> points, PlcPoint? after, IReadOnlyList<PointArea> areas)
    {
        after ??= points.LastOrDefault();
        var area = after is null ? areas.FirstOrDefault() : areas.FirstOrDefault(item => item.Name == after.Area);
        if (area is null) return "";
        var length = after?.Length ?? 1;
        var span = length * area.Step;
        var used = points.Where(point => point.Area == area.Name)
            .SelectMany(point => Enumerable.Range(point.Number, point.Span)).ToHashSet();
        for (var number = after is null ? 0 : after.Number + span; number <= area.LastFor(length); number += area.Step)
        {
            if (!used.Contains(number) && !used.Contains(number + span - 1)) return $"{area.Name}{number}";
        }

        return "";
    }

    /// <summary>紧挨在点位前面的编号，被占用时改取后面的空闲点位。</summary>
    public static string AddressBefore(IReadOnlyList<PlcPoint> points, PlcPoint before, IReadOnlyList<PointArea> areas)
    {
        var number = before.Number - before.Span;
        var free = number >= 0 && !points.Any(point => point.Area == before.Area &&
            point.Number < before.Number && point.Number + point.Span > number);
        return free ? $"{before.Area}{number}" : NextAddress(points, before, areas);
    }

    /// <summary>点位所在的点位区，写法不对或不存在时为空。</summary>
    public static PointArea? AreaOf(string? address, IReadOnlyList<PointArea> areas)
    {
        var name = AreaNameOf(address);
        return areas.FirstOrDefault(area => area.Name == name);
    }

    private static readonly char[] Digits = "0123456789".ToCharArray();

    /// <summary>点位中编号之前的部分，如 D100 为 D。</summary>
    public static string AreaNameOf(string? address) =>
        (address ?? "").Trim().ToUpperInvariant().TrimEnd(Digits);

    /// <summary>点位不适用于这些点位区时返回原因。</summary>
    public static string? Misfit(PlcPoint point, IReadOnlyList<PointArea> areas)
    {
        if (areas.Count == 0) return "该型号没有点位。";
        if (areas.FirstOrDefault(item => item.Name == point.Area) is not { } area)
            return $"点位 {point.Address} 不可用，当前型号支持的点位区为 {string.Join("、", areas.Select(item => item.Name))}。";
        if (area.IsBit != (point.Type == PointType.Bit))
            return area.IsBit ? $"{area.Name} 是位，数据类型只能是“位”。" : $"{area.Name} 是 16 位的字，数据类型不能是“位”。";
        if (point.Number > area.LastFor(point.Length))
            return $"点位 {point.Address} 超出范围，{TextOf(point.Type)}应为 {area.Name}0 至 {area.Name}{area.LastFor(point.Length)}。";
        return point.Number % area.Step == 0 ? null : $"点位 {point.Address} 不可用，{area.Name} 的编号应为 {area.Step} 的倍数。";
    }

    private static PlcPoint? ParseRow(Guid deviceId, PointRow row, IReadOnlyList<PointArea> areas, List<string> reasons)
    {
        var address = (row.Address ?? "").Trim().ToUpperInvariant();
        var digits = address.AsSpan().TrimStart("ABCDEFGHIJKLMNOPQRSTUVWXYZ");
        var area = address[..^digits.Length];
        var number = 0;
        if (address.Length == 0) reasons.Add("缺少点位。");
        else if (area.Length == 0 || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out number))
            reasons.Add($"点位“{address}”格式不对，应类似 D100。");

        var name = (row.Name ?? "").Trim();
        if (name.Length == 0) reasons.Add("缺少名称。");

        var typeText = (row.Type ?? "").Trim();
        var type = Types.FirstOrDefault(item => item.Text == typeText);
        if (type.Text is null) reasons.Add(Unknown("数据类型", typeText, Types.Select(item => item.Text)));

        var scaleText = row.Scale ?? "";
        var presetsText = row.Presets ?? "";
        if (!TryParseScale(scaleText, out var scale)) reasons.Add($"倍数“{scaleText.Trim()}”不对，应为大于 0 的数字。");
        else if (scale != 1 && type is { Text: not null, Type: PointType.Bit }) reasons.Add("“位”不用填倍数。");
        else if (scale != 1 && !string.IsNullOrWhiteSpace(presetsText)) reasons.Add("配置了点表的点位不用填倍数。");

        var presets = PresetTable.Empty;
        if (type.Text is not null && PointPresets.TryParse(presetsText, type.Type, out presets) is { } wrong) reasons.Add(wrong);

        var access = (row.Access ?? "").Trim();
        if (access is not (ReadOnly or ReadWrite)) reasons.Add(Unknown("读写", access, [ReadOnly, ReadWrite]));

        var functionText = row.Function?.Trim() is { Length: > 0 } text ? text : PointFunctions.TextOf(PointFunction.None);
        var function = PointFunctions.All.FirstOrDefault(item => item.Text == functionText);
        if (function.Text is null) reasons.Add(Unknown("功能", functionText, PointFunctions.All.Select(item => item.Text)));
        var identity = ParseIdentity(row.Identity, reasons);
        if (reasons.Count > 0) return null;

        var point = new PlcPoint(deviceId, area, number, name, type.Type, access == ReadWrite, (row.Note ?? "").Trim(), scale,
            presets.Text, areas.FirstOrDefault(item => item.Name == area)?.Step ?? 1, function.Function) { PointId = identity };
        return ValidateBindings(point, row, identity, reasons);
    }

    private static Guid? ParseIdentity(string? text, List<string> reasons)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (Guid.TryParse(text, out var id) && TopologyTree.IsValidNodeId(id)) return id;
        reasons.Add("点位标识应为 UUID v7。");
        return null;
    }

    private static PlcPoint? ValidateBindings(PlcPoint point, PointRow row, Guid? identity, List<string> reasons)
    {
        if (row.Owner is not null || row.Role != PointRole.None)
        {
            point = point.Bind(row.Owner, row.Role);
            if (row.Owner?.Kind == PointOwnerKind.TemperatureZone && row.Role == PointRole.None && identity is null)
                point = point with { PointId = null };
            try { PointBindings.Validate(point); }
            catch (InvalidOperationException ex) { reasons.Add(ex.Message); }
        }
        if (PointFunctions.Misfit(point) is { } reason) reasons.Add(reason);
        return reasons.Count == 0 ? point : null;
    }

    private static string Unknown(string column, string text, IEnumerable<string> allowed) =>
        $"{(text.Length == 0 ? $"缺少{column}" : $"{column}“{text}”不对")}，应为 {string.Join("、", allowed)}。";
}
