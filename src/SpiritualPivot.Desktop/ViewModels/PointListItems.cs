using System.ComponentModel;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>点位表页左侧的一台 PLC。</summary>
public sealed class PointDeviceItem(DeviceDefinition device, string busName, string modelName, IReadOnlyList<PlcPoint> points, IReadOnlyList<PointArea> areas)
{
    public DeviceDefinition Device => device;
    public string Name => device.Name;
    public string Place => $"{busName}  ·  {(device.IsExclusive ? "独占" : $"从站 {device.Address}")}  ·  {modelName}";
    public int Count => Points.Count;
    internal IReadOnlyList<PlcPoint> Points { get; set; } = points;

    /// <summary>可用的点位区，缺少驱动时为空。</summary>
    internal IReadOnlyList<PointArea> Areas => areas;
}

/// <summary>点位列表中的一行，倍数可以直接填写。</summary>
public sealed class PointItem(PlcPoint point, bool canFill) : INotifyPropertyChanged
{
    internal PlcPoint Point { get; set; } = point;
    public string Address => Point.Address;
    public string Name => Point.Name;
    public string Type => PointTable.TextOf(Point.Type);
    public string Scale => PointTable.ScaleOf(Point);
    public string Note => Point.Note;

    /// <summary>已乘倍数的实际值，没有读到时为空。</summary>
    public string? Value
    {
        get;
        internal set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Value)));
        }
    }

    public string? ValueTip => Point.Length == 2 ? "高低字顺序未定，显示原始值" : null;

    /// <summary>开关量没有倍数，缺少驱动时不能填写。</summary>
    public bool CanScale => canFill && Point.Type != PointType.Bit;

    internal bool Contains(string text) =>
        new[] { Address, Name, Note }.Any(value => value.Contains(text, StringComparison.OrdinalIgnoreCase));

    /// <summary>填写结束后显示规范的写法。</summary>
    internal void RefreshScale() => PropertyChanged?.Invoke(this, new(nameof(Scale)));

    public event PropertyChangedEventHandler? PropertyChanged;
}
