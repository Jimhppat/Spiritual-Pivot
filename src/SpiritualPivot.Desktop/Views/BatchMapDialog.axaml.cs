using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.Views;

/// <summary>每种通道各选起始位置，按产品位往下排，先预览再确定。</summary>
public partial class BatchMapDialog : Window
{
    private readonly IReadOnlyList<ChannelTwin> _channels = [];
    private readonly IReadOnlyList<ModuleOption> _modules = [];
    private readonly MapColumnChoice[] _columns = [];
    private readonly Func<IReadOnlyList<ChannelTwin>, IReadOnlyList<ModuleOption>, IReadOnlyList<ChannelColumn>, MapPreview> _preview = null!;
    private readonly Action<IReadOnlyCollection<ChannelBinding>> _apply = null!;
    private MapPreview? _current;

    public BatchMapDialog() => InitializeComponent();

    /// <param name="channels">范围内的通道，按物理顺序，不能为空。</param>
    /// <param name="modules">可选模块，不能为空。</param>
    internal BatchMapDialog(string scope, IReadOnlyList<ChannelTwin> channels, IReadOnlyList<ModuleOption> modules,
        Func<IReadOnlyList<ChannelTwin>, IReadOnlyList<ModuleOption>, IReadOnlyList<ChannelColumn>, MapPreview> preview,
        Action<IReadOnlyCollection<ChannelBinding>> apply) : this()
    {
        (_channels, _modules, _preview, _apply) = (channels, modules, preview, apply);
        Scope.Text = scope;
        ToolTip.SetTip(Scope, scope);
        _columns = [.. channels.Select(channel => channel.Name).Distinct(TopologyTree.NameComparer)
            .Select((name, index) => new MapColumnChoice(name, isFirst: index == 0, modules))];
        ColumnList.ItemsSource = _columns;
        foreach (var column in _columns) column.Changed += ShowPreview;
        ShowPreview();
    }

    private void ShowPreview()
    {
        _current = _preview(_channels, _modules, [.. _columns.Select(column => column.ToColumn()).OfType<ChannelColumn>()]);
        PreviewList.ItemsSource = _current.Rows;
        Status.Text = _current.Problem ?? $"共 {_current.Rows.Count} 个通道";
        ApplyButton.IsEnabled = _current.Problem is null;
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (_current is not { Problem: null } preview) return;
        try
        {
            _apply(preview.Bindings);
            Close();
        }
        catch (InvalidOperationException ex) { Status.Text = ex.Message; }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
