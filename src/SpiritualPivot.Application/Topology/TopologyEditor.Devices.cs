using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Application.Topology;

public sealed partial class TopologyEditor
{
    private readonly List<DeviceDefinition> _devices;

    public IReadOnlyList<DeviceDefinition> GetDevices() => _devices.AsReadOnly();

    /// <summary>在总线上挂 count 个同型号模块，要么全部加入，要么一个也不加。</summary>
    public IReadOnlyList<DeviceDefinition> CreateDevices(Guid busId, DeviceModel model, string name, int station = 1, int count = 1)
    {
        EnsureSessionEditable();
        var created = DeviceDefinition.CreateMany(busId, model, name, station, count);
        DeviceDefinition.Validate(_devices.Concat(created), _buses);
        _devices.AddRange(created);
        _hasChanges = true;
        return created;
    }

    public void UpdateDevice(DeviceDefinition device)
    {
        EnsureSessionEditable();
        device = device with { Name = device.Name.Trim() };
        var index = FindDevice(device.Id);
        if (_devices[index] == device) return;
        DeviceDefinition.Validate(_devices.Where(item => item.Id != device.Id).Append(device), _buses);
        _devices[index] = device;
        _hasChanges = true;
    }

    public void DeleteDevice(Guid id)
    {
        EnsureSessionEditable();
        _devices.RemoveAt(FindDevice(id));
        _hasChanges = true;
    }

    private int FindDevice(Guid id)
    {
        var index = _devices.FindIndex(item => item.Id == id);
        return index >= 0 ? index : throw new KeyNotFoundException($"未找到模块：{id:D}。");
    }
}
