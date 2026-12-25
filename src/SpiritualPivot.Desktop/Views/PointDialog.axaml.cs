using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class PointDialog : Window
{
    private const string NoPresets = "无", SwitchPresets = "开关量", CustomPresets = "自定义";

    private readonly IReadOnlyList<PointArea> _areas = [];
    private readonly Action<PointRow> _apply = _ => { };
    private string? _scale;

    public PointDialog() => InitializeComponent();

    internal PointDialog(string title, PointRow row, IReadOnlyList<PointArea> areas, PointOwnerChoices owners, Action<PointRow> apply) : this()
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
        Level.ItemsSource = owners.Levels;
        Level.SelectedItem = owners.LevelOf(row.Owner);
        ShowOwners(owners, row.Owner, row.Role);
        Level.SelectionChanged += (_, _) => ShowOwners(owners, null, PointRole.None);
        Note.Text = row.Note;
        PointScale.Text = row.Scale;
        LoadPresets(row.Presets);
        Presets.Changed += ShowFields;
        Switch.Changed += ShowFields;
        Address.TextChanged += (_, _) => MatchType();
        Type.SelectionChanged += (_, _) => ShowFields();
        PresetKind.SelectionChanged += (_, _) => ShowPresets(SelectedKind != NoPresets);
        PresetKind.AddHandler(PointerReleasedEvent, OnKindReleased, handledEventsToo: true);
        Function.SelectionChanged += (_, _) => SuggestSwitch();
        MatchType();
        ShowFields();
        Opened += (_, _) => (row.Address.Length == 0 ? Address : PointName).Focus();
    }

    private void ShowOwners(PointOwnerChoices owners, PointOwner? selected, PointRole role)
    {
        if (Level.SelectedItem is not OwnerLevel level) return;
        var choices = owners.For(level).ToArray();
        BelongsTo.ItemsSource = choices;
        BelongsTo.SelectedItem = choices.FirstOrDefault(item => item.Owner == selected);
        BelongsTo.IsEnabled = Signal.IsEnabled = level.Kind.HasValue;
        Signal.ItemsSource = Enum.GetValues<PointRole>().Where(value => PointBindings.Allows(level.Kind, value))
            .Select(value => new SignalChoice(value)).ToArray();
        Signal.SelectedItem = new SignalChoice(role);
    }

    // 位只有一种类型，直接选好并锁定。
    private void MatchType()
    {
        if (PointTable.AreaOf(Address.Text, _areas) is not { } area) return;
        var bit = PointTable.TextOf(PointType.Bit);
        Type.IsEnabled = !area.IsBit;
        if (area.IsBit) Type.SelectedItem = bit;
        else if (Equals(Type.SelectedItem, bit)) Type.SelectedItem = PointTable.TextOf(PointType.Int16);
    }

    private PointType SelectedType => PointTable.Types.FirstOrDefault(item => item.Text == Type.SelectedItem as string).Type;
    private string? SelectedKind => PointPresets.Supports(SelectedType) ? PresetKind.SelectedItem as string : NoPresets;

    private void LoadPresets(string text)
    {
        _ = PointPresets.TryParse(text, SelectedType, out var table);
        Presets.Load(table.Options);
        Switch.Load(table);
        PresetKind.ItemsSource = new[] { NoPresets, SwitchPresets, CustomPresets };
        PresetKind.SelectedItem = text.Length == 0 ? NoPresets : table.Switch is null ? CustomPresets : SwitchPresets;
    }

    // 再点一次已选中的选项不算变化，也要展开。
    private void OnKindReleased(object? sender, PointerReleasedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ComboBoxItem>(includeSelf: true) is not null) ShowPresets(SelectedKind != NoPresets);
    }

    // 启停和复位都是开关量，选了功能就不用再选点表。
    private void SuggestSwitch()
    {
        var function = PointFunctions.All.FirstOrDefault(item => item.Text == Function.SelectedItem as string).Function;
        if (function is PointFunction.StartStop or PointFunction.Reset && SelectedKind == NoPresets && PresetKind.IsEnabled)
            PresetKind.SelectedItem = SwitchPresets;
    }

    // 用不上的字段变灰而不隐藏，弹窗高度不会跳动。
    private void ShowFields()
    {
        var isBit = SelectedType == PointType.Bit;
        PresetKind.IsEnabled = PointPresets.Supports(SelectedType);
        PresetFields.IsVisible = SelectedKind != NoPresets;
        Switch.IsVisible = SelectedKind == SwitchPresets;
        Presets.IsVisible = SelectedKind == CustomPresets;
        Switch.LockValues(isBit);
        if (SelectedKind == NoPresets) PresetPane.IsVisible = false;
        EditPresets.Content = PresetPane.IsVisible ? "收起" : "编辑";
        LockScale(isBit || SelectedKind != NoPresets);
        PresetNames.Text = Switch.IsVisible ? Switch.Names : Presets.Names;
        ToolTip.SetTip(PresetNames, PresetNames.Text);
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
        if (Presets.IsVisible) Presets.EnsureRow();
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
        if (SelectedKind == NoPresets) return "";
        try { return SelectedKind == SwitchPresets ? Switch.GetPresets(SelectedType) : Presets.GetPresets(SelectedType); }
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
            var owner = (BelongsTo.SelectedItem as OwnerChoice)?.Owner;
            if (Level.SelectedItem is OwnerLevel { Kind: not null } && owner is null)
                throw new ArgumentException("请选择所属对象。没有可选对象时，请先创建节点或分区。");
            _apply(new PointRow(0, Address.Text ?? "", PointName.Text ?? "", Type.SelectedItem as string ?? "",
                Access.SelectedItem as string ?? "", Note.Text ?? "", PointScale.Text ?? "",
                ReadPresets(), Function.SelectedItem as string)
            {
                Owner = owner, Role = (Signal.SelectedItem as SignalChoice)?.Role ?? PointRole.None
            });
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            Error.Text = ex.Message;
            Error.IsVisible = true;
            Dispatcher.UIThread.Post(() => Error.BringIntoView(), DispatcherPriority.Background);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
