using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>点位绑定视图中的一行。</summary>
public sealed class PointBindingItem(PointBinding binding, PlcPoint point, string plcName, string channelName, bool showsChannel)
{
    internal const string Nothing = "不写";

    internal PointBinding Binding => binding;
    public string Address => point.Address;
    public string Name => point.Name;
    public string Plc => plcName;
    public string Channel => channelName;
    public bool ShowsChannel => showsChannel;
    public string OnStart => TextOf(binding.OnStart);
    public string OnStop => TextOf(binding.OnStop);

    // 倍数改过以后，显示实际会写入的值。
    private string TextOf(string text) => text.Length == 0 ? Nothing : PointControl.FromText(point, text).Name;
}

/// <summary>绑定弹窗中可选的一台 PLC。</summary>
internal sealed record BindablePlc(DeviceDefinition Device, IReadOnlyList<BindablePoint> Points)
{
    public override string ToString() => Device.Name;
}

/// <summary>绑定弹窗中可选的一个点位。</summary>
internal sealed record BindablePoint(PlcPoint Point)
{
    public override string ToString() => $"{Point.Address}  {Point.Name}";
}
