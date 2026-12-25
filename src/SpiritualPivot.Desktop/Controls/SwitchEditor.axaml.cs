using Avalonia.Controls;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>编辑开关量的点表，固定 OFF 和 ON 两行。</summary>
public partial class SwitchEditor : UserControl
{
    public SwitchEditor()
    {
        InitializeComponent();
        Load(PresetTable.Empty);
    }

    /// <summary>名称变化后触发。</summary>
    internal event Action? Changed;

    /// <summary>两个名称，供收起时查看。</summary>
    internal string Names => $"{NameOf(OffName)}、{NameOf(OnName)}";

    /// <summary>自定义点表带入参数 0 和 1，缺少的用默认值。</summary>
    internal void Load(PresetTable table)
    {
        var off = table.Switch?.Off ?? table.Options.FirstOrDefault(option => option.Value == 0) ?? new(0, "OFF");
        var on = table.Switch?.On ?? table.Options.FirstOrDefault(option => option.Value == 1) ?? new(1, "ON");
        (OffValue.Text, OffName.Text) = ($"{off.Value}", off.Name);
        (OnValue.Text, OnName.Text) = ($"{on.Value}", on.Name);
    }

    /// <summary>位只有 0 和 1，已经反接的保持原样。</summary>
    internal void LockValues(bool isBit)
    {
        OffValue.IsEnabled = OnValue.IsEnabled = !isBit;
        if (isBit && (OffValue.Text, OnValue.Text) is not ("1", "0")) (OffValue.Text, OnValue.Text) = ("0", "1");
    }

    /// <exception cref="ArgumentException">触发值或名称不对。</exception>
    internal string GetPresets(PointType type) =>
        PointPresets.FromSwitch((OffValue.Text, OffName.Text), (OnValue.Text, OnName.Text), type);

    private static string? NameOf(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? box.PlaceholderText : box.Text.Trim();

    private void OnNameChanged(object? sender, TextChangedEventArgs e) => Changed?.Invoke();
}
