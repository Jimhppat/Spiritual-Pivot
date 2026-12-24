using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Desktop.Views;

public partial class PointDialog : Window
{
    private readonly IReadOnlyList<PointArea> _areas = [];
    private readonly Action<PointRow> _apply = _ => { };
    private string? _scale;

    public PointDialog() => InitializeComponent();

    internal PointDialog(string title, PointRow row, IReadOnlyList<PointArea> areas, Action<PointRow> apply) : this()
    {
        (Title, _areas, _apply) = (title, areas, apply);
        Type.ItemsSource = PointTable.Types.Select(item => item.Text).ToArray();
        Access.ItemsSource = new[] { PointTable.ReadOnly, PointTable.ReadWrite };
        Function.ItemsSource = PointFunctions.All.Select(item => item.Text).ToArray();
        Address.Text = row.Address;
        PointName.Text = row.Name;
        Type.SelectedItem = row.Type;
        Access.SelectedItem = row.Access;
        Function.SelectedItem = row.Function ?? PointFunctions.TextOf(PointFunction.None);
        Note.Text = row.Note;
        PointScale.Text = row.Scale;
        Presets.Load(row.Presets);
        Presets.Changed += ShowFields;
        HasPresets.IsChecked = row.Presets.Length > 0;
        Address.TextChanged += (_, _) => MatchType();
        Type.SelectionChanged += (_, _) => ShowFields();
        HasPresets.IsCheckedChanged += (_, _) => ShowFields();
        MatchType();
        ShowFields();
        Opened += (_, _) => (row.Address.Length == 0 ? Address : PointName).Focus();
    }

    // 开关量只有一种类型，直接选好并锁定。
    private void MatchType()
    {
        if (PointTable.AreaOf(Address.Text, _areas) is not { } area) return;
        var bit = PointTable.TextOf(PointType.Bit);
        Type.IsEnabled = !area.IsBit;
        if (area.IsBit) Type.SelectedItem = bit;
        else if (Equals(Type.SelectedItem, bit)) Type.SelectedItem = PointTable.TextOf(PointType.Int16);
    }

    private PointType SelectedType => PointTable.Types.FirstOrDefault(item => item.Text == Type.SelectedItem as string).Type;
    private bool UsesPresets => PointPresets.Supports(SelectedType) && HasPresets.IsChecked == true;

    // 用不上的字段变灰而不隐藏，弹窗高度不会跳动。
    private void ShowFields()
    {
        HasPresets.IsEnabled = PointPresets.Supports(SelectedType);
        EditPresets.IsEnabled = PresetNames.IsVisible = UsesPresets;
        if (!UsesPresets) PresetPane.IsVisible = false;
        EditPresets.Content = PresetPane.IsVisible ? "收起" : "编辑";
        LockScale(SelectedType == PointType.Bit || UsesPresets);
        PresetNames.Text = Presets.Names;
        ToolTip.SetTip(PresetNames, Presets.Names);
    }

    // 不换算时倍数固定为 1，恢复后还是原来填的。
    private void LockScale(bool locked)
    {
        if (locked != PointScale.IsEnabled) return;
        if (locked) _scale = PointScale.Text;
        PointScale.Text = locked || string.IsNullOrWhiteSpace(_scale) ? "1" : _scale;
        PointScale.IsEnabled = !locked;
    }

    private void OnEditPresetsClick(object? sender, RoutedEventArgs e) => ShowPresets(!PresetPane.IsVisible);

    private void ShowPresets(bool open)
    {
        PresetPane.IsVisible = open;
        ShowFields();
        if (!open) return;
        Presets.EnsureRow();
        Dispatcher.UIThread.Post(KeepOnScreen, DispatcherPriority.Background);
    }

    // 展开后右边超出屏幕时，把弹窗向左移。
    private void KeepOnScreen()
    {
        if (Screens.ScreenFromWindow(this) is not { } screen) return;
        var right = Position.X + (int)Math.Ceiling((FrameSize ?? ClientSize).Width * screen.Scaling);
        if (right > screen.WorkingArea.Right)
            Position = Position.WithX(Math.Max(screen.WorkingArea.X, Position.X - (right - screen.WorkingArea.Right)));
    }

    // 点表有错时展开，方便直接修改。
    private string ReadPresets()
    {
        if (!UsesPresets) return "";
        try { return Presets.GetPresets(SelectedType); }
        catch (ArgumentException)
        {
            ShowPresets(true);
            throw;
        }
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _apply(new PointRow(0, Address.Text ?? "", PointName.Text ?? "", Type.SelectedItem as string ?? "",
                Access.SelectedItem as string ?? "", Note.Text ?? "", PointScale.Text ?? "",
                ReadPresets(), Function.SelectedItem as string));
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
