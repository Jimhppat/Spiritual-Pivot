using SpiritualPivot.Application.Connections;

namespace SpiritualPivot.Application.Topology;

public sealed partial class TopologyEditor
{
    private readonly List<BusDefinition> _buses;

    public IReadOnlyList<BusDefinition> GetBuses() => _buses.AsReadOnly();

    public BusDefinition CreateBus(string name, BusEndpoint endpoint, BusTimeouts? timeouts = null)
    {
        EnsureSessionEditable();
        var bus = new BusDefinition(Guid.CreateVersion7(), name, endpoint, timeouts);
        BusDefinition.Validate(_buses.Append(bus));
        _buses.Add(bus);
        _hasChanges = true;
        return bus;
    }

    public void RenameBus(Guid id, string name)
    {
        var bus = _buses[FindBus(id)];
        UpdateBus(new BusDefinition(id, name, bus.Endpoint, bus.Timeouts));
    }

    public void UpdateBus(BusDefinition bus)
    {
        EnsureSessionEditable();
        var index = FindBus(bus.Id);
        if (_buses[index] == bus) return;
        BusDefinition.Validate(_buses.Where(item => item.Id != bus.Id).Append(bus));
        _buses[index] = bus;
        _hasChanges = true;
    }

    /// <summary>删除总线，挂在上面的模块一起删除。</summary>
    public void DeleteBus(Guid id)
    {
        EnsureSessionEditable();
        _buses.RemoveAt(FindBus(id));
        _devices.RemoveAll(device => device.BusId == id);
        _hasChanges = true;
    }

    private int FindBus(Guid id)
    {
        var index = _buses.FindIndex(item => item.Id == id);
        return index >= 0 ? index : throw new KeyNotFoundException($"未找到总线：{id:D}。");
    }
}
