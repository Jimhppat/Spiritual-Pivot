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

/// <summary>点位列表中的一行。</summary>
/// <param name="isAllowed">当前账号可以下发这个点位。</param>
public sealed class PointItem(PlcPoint point, bool canFill, bool isAllowed, string owner = "") : INotifyPropertyChanged
{
    private static readonly string[] FieldNames = Enum.GetNames<PointField>();

    internal PlcPoint Point { get; set; } = point;
    public string Address => Point.Address;
    public string Name => Point.Name;
    public string Type => PointTable.TextOf(Point.Type);
    public string Scale => PointTable.ScaleOf(Point);
    public string Function => Point.Function == PointFunction.None ? "" : PointFunctions.TextOf(Point.Function);
    public string Owner => owner;
    public string Signal => Point.Role == PointRole.None ? "" : PointBindings.Label(Point.Role);
    public string Note => Point.Note;
    public string Presets => PointPresets.Format(PointPresets.Of(Point), "  ");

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

    /// <summary>有倍数的点位才能填写，缺少驱动时不能填写。</summary>
    public bool CanScale => canFill && Point.HasScale;

    /// <summary>只选中这一行时，点位和名称可以直接修改。</summary>
    public bool IsEditing
    {
        get;
        internal set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(IsEditing)));
        }
    }

    /// <summary>读写点位才能下发，上一次完成前不能再发。</summary>
    public bool CanSend => canFill && isAllowed && PointControl.Supports(Point);
    public bool IsIdle
    {
        get;
        internal set
        {
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(IsIdle)));
        }
    } = true;

    internal bool Contains(string text) =>
        Address.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Note.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Owner.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Signal.Contains(text, StringComparison.OrdinalIgnoreCase);

    internal string TextOf(PointField field) => field switch
    {
        PointField.Address => Address,
        PointField.Name => Name,
        _ => Scale
    };

    /// <summary>填写结束后显示规范的写法。</summary>
    internal void RefreshFields()
    {
        foreach (var field in FieldNames) PropertyChanged?.Invoke(this, new(field));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
