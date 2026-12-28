using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Application.Topology;

/// <summary>拓扑编辑会话中的总线、模块与点表草稿。</summary>
internal sealed class BusDeviceDraft
{
    private readonly List<BusDefinition> _buses;
    private readonly List<DeviceDefinition> _devices;
    private readonly List<PlcPoint> _points;

    public BusDeviceDraft(IReadOnlyList<BusDefinition> buses, IReadOnlyList<DeviceDefinition> devices,
        IReadOnlyList<PlcPoint> points)
    {
        _buses = [.. buses];
        BusDefinition.Validate(_buses);
        _devices = [.. devices];
        DeviceDefinition.Validate(_devices, _buses);
        _points = [.. points];
        PlcPoint.Validate(_points, _devices);
    }

    public IReadOnlyList<BusDefinition> Buses => _buses.AsReadOnly();
    public IReadOnlyList<DeviceDefinition> Devices => _devices.AsReadOnly();
    public IReadOnlyList<PlcPoint> Points => _points.AsReadOnly();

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
        _points.RemoveAll(point => _devices.All(device => device.Id != point.DeviceId));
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

    public void DeleteDevice(Guid id)
    {
        _devices.RemoveAt(FindDevice(id));
        _points.RemoveAll(point => point.DeviceId == id);
    }

    public bool ReplacePoints(Guid deviceId, IReadOnlyList<PlcPoint> points)
    {
        var device = _devices[FindDevice(deviceId)];
        if (points.Any(point => point.DeviceId != device.Id))
            throw new InvalidOperationException($"点位不属于模块“{device.Name}”。");
        PlcPoint.Validate(_points.Where(point => point.DeviceId != deviceId).Concat(points), _devices);
        if (_points.Where(point => point.DeviceId == deviceId).SequenceEqual(points)) return false;
        _points.RemoveAll(point => point.DeviceId == deviceId);
        _points.AddRange(points);
        return true;
    }

    /// <summary>插在指定点位之前，未指定时放到末尾。</summary>
    public bool AddPoint(PlcPoint point, PlcPoint? before)
    {
        var table = GetPoints(point.DeviceId);
        CheckConflict(table, point);
        table.Insert(before is null ? table.Count : FindPoint(table, before), point);
        return ReplacePoints(point.DeviceId, table);
    }

    public bool UpdatePoint(PlcPoint current, PlcPoint next)
    {
        var table = GetPoints(current.DeviceId);
        var index = FindPoint(table, current);
        CheckConflict(table.Where(point => point != current), next);
        table[index] = next;
        return ReplacePoints(current.DeviceId, table);
    }

    public bool DeletePoints(Guid deviceId, IReadOnlyCollection<PlcPoint> points)
    {
        var removed = points.ToHashSet();
        return ReplacePoints(deviceId, [.. GetPoints(deviceId).Where(point => !removed.Contains(point))]);
    }

    public void ReleaseOwners(PointOwnerKind kind, IEnumerable<Guid> ids)
    {
        var removed = ids.ToHashSet();
        for (var i = 0; i < _points.Count; i++)
            if (_points[i].Owner is { } owner && owner.Kind == kind && removed.Contains(owner.Id))
                _points[i] = _points[i].Bind(null);
    }

    public List<PlcPoint> GetPoints(Guid deviceId) => [.. _points.Where(point => point.DeviceId == deviceId)];

    // 改动的点位最后校验，报错时指出占用它的其他点位。
    private void CheckConflict(IEnumerable<PlcPoint> others, PlcPoint point) =>
        PlcPoint.Validate(others.Append(point), [_devices[FindDevice(point.DeviceId)]]);

    private static int FindPoint(List<PlcPoint> table, PlcPoint point)
    {
        var index = table.IndexOf(point);
        return index >= 0 ? index : throw new KeyNotFoundException($"未找到点位 {point.Address}。");
    }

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
