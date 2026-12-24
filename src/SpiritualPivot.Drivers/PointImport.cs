using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Drivers;

/// <summary>一张表格导入到模块的检查结果，有错误时不应导入。</summary>
/// <param name="NewModel">表格适用于另一个型号时，需要换成它。</param>
public sealed record PointImport(IReadOnlyList<PlcPoint> Points, IReadOnlyList<string> Errors, DeviceModel? NewModel)
{
    /// <summary>当前型号没有表格中的点位区时，改按适合的型号检查。</summary>
    public static PointImport Check(DeviceDefinition device, IReadOnlyList<PointRow> rows, DriverLibrary drivers)
    {
        var used = rows.Select(row => PointTable.AreaNameOf(row.Address)).Where(name => name.Length > 0).ToHashSet();
        var candidates = Supports(device) ? [] : drivers.Models.Where(Fits).ToArray();
        if (candidates.Length > 1)
            return new([], [$"这张表适用于 {string.Join("、", candidates.Select(model => model.Name))}，请先在“连接管理”中选择模块的型号。"], null);

        var model = candidates.SingleOrDefault();
        var (points, errors) = PointTable.Parse(device.Id, rows, drivers.AreasOf(model is null ? device : device with { Model = model.Id }));
        return new(points, errors, model);

        bool Supports(DeviceDefinition target) => used.IsSubsetOf(drivers.AreasOf(target).Select(area => area.Name));

        // 从站号不变，新型号必须也能用它。
        bool Fits(DeviceModel other) => Supports(device with { Model = other.Id }) &&
            (other.MaxStation is { } max ? int.TryParse(device.Address, out var station) && station <= max : device.IsExclusive);
    }
}
