using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>总线上的单个模块展示项。</summary>
public sealed class DeviceItem(DeviceDefinition device, DeviceModel model)
{
    public DeviceDefinition Device => device;
    public DeviceModel Model => model;

    /// <summary>驱动不能核实的型号只能人工确认。</summary>
    public string ModelText => model.IsMissing ? model.Name
        : $"{model.Category}  ·  {model.Name}{(model.CanConfirm ? "" : "  ·  型号未核实")}";
    public string Name => device.Name;
    public bool IsExclusive => device.IsExclusive;
    public int Station => IsExclusive ? 0 : int.Parse(device.Address);
    public string Slot => IsExclusive ? "独占" : $"从站 {device.Address}";
}

/// <summary>连接管理列表中的单条总线展示项。</summary>
public sealed class BusRow(BusDefinition bus, BusDefinition? saved, BusStatus? snapshot, IReadOnlyList<DeviceItem> devices)
{
    public IReadOnlyList<DeviceItem> Devices => devices;
    public bool IsExclusive => devices.Any(item => item.IsExclusive);
    public int NextStation => Enumerable.Range(1, devices.Count + 1).First(number => devices.All(item => item.Station != number));
    public string Summary => $"{Endpoint}  ·  模块 {devices.Count}";
    public BusDefinition Bus => bus;
    public string Name => bus.Name;
    public string Kind => bus.Endpoint is SerialEndpoint ? "串口" : "TCP";
    public string Endpoint => bus.Endpoint switch
    {
        SerialEndpoint serial => $"{serial.PortName}  ·  {serial.BaudRate}  {serial.DataBits}{serial.Parity.ToString()[0]}{serial.StopBits}",
        TcpClientEndpoint tcp => tcp.Address.Contains(':') ? $"[{tcp.Address}]:{tcp.Port}" : $"{tcp.Address}:{tcp.Port}",
        _ => throw new InvalidOperationException("未知的总线类型。")
    };
    public bool Active => snapshot is { State: BusState.Connecting or BusState.Connected or BusState.Disconnecting }
        or { ReleasePending: true };
    public bool CanToggle => saved is not null && saved.HasSameConnection(bus) && snapshot is { State: not BusState.Disconnecting };
    public bool CanProbe => CanToggle && snapshot is { State: not BusState.Connecting, IsAcquired: false, ReleasePending: false };
    public string Action => snapshot?.State == BusState.Connecting ? "取消连接" : Active ? "断开" : "连接";
    public string? Error => snapshot?.LastError;
    public bool HasError => !string.IsNullOrEmpty(Error);
    public string Status => snapshot?.State switch
    {
        BusState.Connecting => "连接中",
        BusState.Connected when snapshot.IsAcquired => "使用中",
        BusState.Connected => bus.Endpoint is SerialEndpoint ? "串口已打开" : "TCP 已连接",
        BusState.Disconnecting => "断开中",
        BusState.Faulted => snapshot.ReleasePending ? "释放未完成" : BusLine.Describe(snapshot.Link),
        _ => saved != bus ? "待保存" : snapshot is null ? "仿真时停用" : "未连接"
    };
}
