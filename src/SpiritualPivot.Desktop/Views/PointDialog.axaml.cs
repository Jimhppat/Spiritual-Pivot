using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Desktop.Views;

public partial class PointDialog : Window
{
    private readonly IReadOnlyList<PointArea> _areas = [];
    private readonly Action<PointRow> _apply = _ => { };

    public PointDialog() => InitializeComponent();

    internal PointDialog(string title, PointRow row, IReadOnlyList<PointArea> areas, Action<PointRow> apply) : this()
    {
        (Title, _areas, _apply) = (title, areas, apply);
        Type.ItemsSource = PointTable.Types.Select(item => item.Text).ToArray();
        Access.ItemsSource = new[] { PointTable.ReadOnly, PointTable.ReadWrite };
        Address.Text = row.Address;
        PointName.Text = row.Name;
        Type.SelectedItem = row.Type;
        Access.SelectedItem = row.Access;
        Note.Text = row.Note;
        PointScale.Text = row.Scale;
        Address.TextChanged += (_, _) => MatchType();
        MatchType();
        Opened += (_, _) => (row.Address.Length == 0 ? Address : PointName).Focus();
    }

    // 开关量只有一种类型且没有倍数，直接选好并锁定。
    private void MatchType()
    {
        if (PointTable.AreaOf(Address.Text, _areas) is not { } area) return;
        var bit = PointTable.TextOf(PointType.Bit);
        Type.IsEnabled = ScaleField.IsVisible = !area.IsBit;
        if (area.IsBit) Type.SelectedItem = bit;
        else if (Equals(Type.SelectedItem, bit)) Type.SelectedItem = PointTable.TextOf(PointType.Int16);
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _apply(new PointRow(0, Address.Text ?? "", PointName.Text ?? "", Type.SelectedItem as string ?? "",
                Access.SelectedItem as string ?? "", Note.Text ?? "", ScaleField.IsVisible ? PointScale.Text ?? "" : ""));
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            Error.Text = ex.Message;
            Error.IsVisible = true;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
