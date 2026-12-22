using System.Globalization;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Devices;

/// <summary>可以挂到总线上的模块型号。</summary>
/// <param name="Id">写入项目文件，与驱动的型号标识一致，发布后不得更改。</param>
/// <param name="Name">界面显示的名称。</param>
/// <param name="MaxStation">从站号的最大值，最小为 1。为 null 表示没有从站号，模块独占总线。</param>
public sealed record DeviceModel(string Id, string Name, int? MaxStation)
{
    /// <summary>可以选用的全部型号。</summary>
    public static IReadOnlyList<DeviceModel> All { get; } = [new("inovance-easy302", "汇川 Easy302", 247)];
}

/// <summary>总线上的一个模块。地址是十进制从站号，没有从站号的型号为空。</summary>
public sealed record DeviceDefinition(Guid Id, string Name, Guid BusId, string Model, string Address)
{
    /// <summary>生成 count 个同型号模块，从站号自 station 起连续。多于一个时，名称后加上各自的从站号。</summary>
    public static DeviceDefinition[] CreateMany(Guid busId, DeviceModel model, string name, int station, int count)
    {
        name = name.Trim();
        if (count < 1) throw new ArgumentException("数量必须为正整数。");
        if (model.MaxStation is not int max)
        {
            if (count > 1) throw new ArgumentException($"{model.Name} 没有从站号，独占总线，只能挂一个。");
            return [new(Guid.CreateVersion7(), name, busId, model.Id, "")];
        }

        var last = (long)station + count - 1;
        if (station < 1 || last > max)
            throw new ArgumentException(count == 1 ? $"从站号应为 1 至 {max}。" : $"从站号 {station} 至 {last} 超出范围，应为 1 至 {max}。");
        return [.. Enumerable.Range(station, count).Select(number => new DeviceDefinition(Guid.CreateVersion7(),
            count == 1 ? name : $"{name}-{number:D2}", busId, model.Id, number.ToString(CultureInfo.InvariantCulture)))];
    }

    /// <summary>有从站号的模块可以共用一条总线，从站号不能重复。没有从站号的模块独占总线。</summary>
    public static void Validate(IEnumerable<DeviceDefinition> devices, IEnumerable<BusDefinition> buses,
        IEnumerable<DeviceModel>? models = null)
    {
        var known = (models ?? DeviceModel.All).ToDictionary(model => model.Id);
        var mounted = buses.ToDictionary(bus => bus.Id, _ => new List<(DeviceDefinition Device, DeviceModel Model)>());
        var ids = new HashSet<Guid>();
        foreach (var device in devices)
        {
            if (!TopologyTree.IsValidNodeId(device.Id) || !ids.Add(device.Id)) throw new InvalidOperationException("模块标识无效或重复。");
            if (string.IsNullOrWhiteSpace(device.Name)) throw new InvalidOperationException("模块名称不能为空。");
            if (!known.TryGetValue(device.Model, out var model))
                throw new InvalidOperationException($"模块“{device.Name}”的型号“{device.Model}”不受支持。");
            if (!mounted.TryGetValue(device.BusId, out var siblings))
                throw new InvalidOperationException($"模块“{device.Name}”所在的总线不存在。");
            if (model.MaxStation is int max ? !IsStation(device.Address, max) : device.Address.Length != 0)
                throw new InvalidOperationException(model.MaxStation is null
                    ? $"模块“{device.Name}”没有从站号，地址必须为空。" : $"模块“{device.Name}”的从站号应为 1 至 {model.MaxStation}。");

            foreach (var (other, otherModel) in siblings)
            {
                if ((otherModel.MaxStation is null ? other : model.MaxStation is null ? device : null) is { } exclusive)
                    throw new InvalidOperationException($"模块“{exclusive.Name}”没有从站号，独占总线，不能与其他模块共用。");
                if (TopologyTree.NameComparer.Equals(other.Name, device.Name))
                    throw new InvalidOperationException($"该总线已有同名模块“{device.Name}”。");
                if (other.Address == device.Address)
                    throw new InvalidOperationException($"从站号 {device.Address} 已被模块“{other.Name}”使用。");
            }
            siblings.Add((device, model));
        }
    }

    // 同一个从站号只有一种写法，按文字比较就能发现重复。
    private static bool IsStation(string address, int max) =>
        int.TryParse(address, NumberStyles.None, CultureInfo.InvariantCulture, out var station) &&
        station >= 1 && station <= max && address == station.ToString(CultureInfo.InvariantCulture);
}
