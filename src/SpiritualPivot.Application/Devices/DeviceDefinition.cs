using System.Globalization;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Devices;

/// <summary>可以挂到总线上的模块型号。</summary>
/// <param name="Id">写入项目文件，与驱动的型号标识一致。</param>
/// <param name="Category">类型的显示名称，由驱动决定，不写入项目。</param>
/// <param name="MaxStation">最大从站号；为 null 表示独占总线。</param>
/// <param name="IsMissing">没有加载到对应的驱动。</param>
/// <param name="CanConfirm">驱动能从设备核实型号。</param>
/// <param name="LineCount">有几路，PLC 和缺少驱动时为 0。</param>
public sealed record DeviceModel(string Id, string Name, string Category, int? MaxStation, bool IsMissing = false, bool CanConfirm = false,
    int LineCount = 0)
{
    /// <summary>各路能做的模式，由驱动决定。</summary>
    public IReadOnlyList<FunctionMode> Modes { get; init; } = [];

    public bool Supports(ChannelFunction function) => Modes.Any(mode => ChannelFunctions.FunctionOf(mode) == function);

    /// <summary>校验从站号并转成写入项目的地址。</summary>
    public string AddressOf(int station) => MaxStation is not int max ? ""
        : station >= 1 && station <= max ? station.ToString(CultureInfo.InvariantCulture)
        : throw new ArgumentException($"从站号应为 1 至 {max}。");
}

/// <summary>总线上的一个模块。地址是十进制从站号，没有从站号的型号为空。</summary>
public sealed record DeviceDefinition(Guid Id, string Name, Guid BusId, string Model, string Address)
{
    /// <summary>批量生成连续从站号的同型号模块。</summary>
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

    /// <summary>没有从站号的模块独占总线。</summary>
    public bool IsExclusive => Address.Length == 0;

    /// <summary>校验归属、名称和从站号，不要求认识型号。</summary>
    public static void Validate(IEnumerable<DeviceDefinition> devices, IEnumerable<BusDefinition> buses)
    {
        var mounted = buses.ToDictionary(bus => bus.Id, _ => new List<DeviceDefinition>());
        var ids = new HashSet<Guid>();
        foreach (var device in devices)
        {
            if (!TopologyTree.IsValidNodeId(device.Id) || !ids.Add(device.Id)) throw new InvalidOperationException("模块标识无效或重复。");
            if (string.IsNullOrWhiteSpace(device.Name)) throw new InvalidOperationException("模块名称不能为空。");
            if (string.IsNullOrWhiteSpace(device.Model)) throw new InvalidOperationException($"模块“{device.Name}”没有型号。");
            if (!mounted.TryGetValue(device.BusId, out var siblings))
                throw new InvalidOperationException($"模块“{device.Name}”所在的总线不存在。");
            if (!device.IsExclusive && !IsStation(device.Address))
                throw new InvalidOperationException($"模块“{device.Name}”的从站号应为正整数。");

            foreach (var other in siblings)
            {
                if ((other.IsExclusive ? other : device.IsExclusive ? device : null) is { } exclusive)
                    throw new InvalidOperationException($"模块“{exclusive.Name}”没有从站号，独占总线，不能与其他模块共用。");
                if (TopologyTree.NameComparer.Equals(other.Name, device.Name))
                    throw new InvalidOperationException($"该总线已有同名模块“{device.Name}”。");
                if (other.Address == device.Address)
                    throw new InvalidOperationException($"从站号 {device.Address} 已被模块“{other.Name}”使用。");
            }
            siblings.Add(device);
        }
    }

    // 同一个从站号只有一种写法，按文字比较就能发现重复。
    private static bool IsStation(string address) =>
        int.TryParse(address, NumberStyles.None, CultureInfo.InvariantCulture, out var station) &&
        station >= 1 && address == station.ToString(CultureInfo.InvariantCulture);
}
