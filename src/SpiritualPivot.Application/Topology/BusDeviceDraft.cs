using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Application.Topology;

/// <summary>拓扑编辑会话中的总线与模块草稿。</summary>
internal sealed class BusDeviceDraft
{
    private readonly List<BusDefinition> _buses;
    private readonly List<DeviceDefinition> _devices;

    public BusDeviceDraft(IReadOnlyList<BusDefinition> buses, IReadOnlyList<DeviceDefinition> devices)
    {
        _buses = [.. buses];
        BusDefinition.Validate(_buses);
        _devices = [.. devices];
        DeviceDefinition.Validate(_devices, _buses);
    }

    public IReadOnlyList<BusDefinition> Buses => _buses.AsReadOnly();
    public IReadOnlyList<DeviceDefinition> Devices => _devices.AsReadOnly();

    public BusDefinition CreateBus(string name, BusEndpoint endpoint, BusTimeouts? timeouts)
    {
        var bus = new BusDefinition(Guid.CreateVersion7(), name, endpoint, timeouts);
        BusDefinition.Validate(_buses.Append(bus));
        _buses.Add(bus);
        return bus;
    }

    public bool RenameBus(Guid id, string name)
    {
        var bus = _buses[FindBus(id)];
        return UpdateBus(new BusDefinition(id, name, bus.Endpoint, bus.Timeouts));
    }

    public bool UpdateBus(BusDefinition bus)
    {
        var index = FindBus(bus.Id);
        if (_buses[index] == bus) return false;
        BusDefinition.Validate(_buses.Where(item => item.Id != bus.Id).Append(bus));
        _buses[index] = bus;
        return true;
    }

    public void DeleteBus(Guid id)
    {
        _buses.RemoveAt(FindBus(id));
        _devices.RemoveAll(device => device.BusId == id);
    }

    public IReadOnlyList<DeviceDefinition> CreateDevices(Guid busId, DeviceModel model, string name, int station, int count)
    {
        var created = DeviceDefinition.CreateMany(busId, model, name, station, count);
        DeviceDefinition.Validate(_devices.Concat(created), _buses);
        _devices.AddRange(created);
        return created;
    }

    public bool UpdateDevice(DeviceDefinition device)
    {
        device = device with { Name = device.Name.Trim() };
        var index = FindDevice(device.Id);
        if (_devices[index] == device) return false;
        DeviceDefinition.Validate(_devices.Where(item => item.Id != device.Id).Append(device), _buses);
        _devices[index] = device;
        return true;
    }

    public void DeleteDevice(Guid id) => _devices.RemoveAt(FindDevice(id));

    private int FindBus(Guid id)
    {
        var index = _buses.FindIndex(item => item.Id == id);
        return index >= 0 ? index : throw new KeyNotFoundException($"未找到总线：{id:D}。");
    }

    private int FindDevice(Guid id)
    {
        var index = _devices.FindIndex(item => item.Id == id);
        return index >= 0 ? index : throw new KeyNotFoundException($"未找到模块：{id:D}。");
    }
}
