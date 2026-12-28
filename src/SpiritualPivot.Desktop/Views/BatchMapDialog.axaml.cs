using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Channels;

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
    /// <param name="modules">全部有路数的模块。</param>
    /// <param name="columns">各通道的选项，至少一种能映射。</param>
    internal BatchMapDialog(string scope, IReadOnlyList<ChannelTwin> channels, IReadOnlyList<ModuleOption> modules,
        MapColumnChoice[] columns,
        Func<IReadOnlyList<ChannelTwin>, IReadOnlyList<ModuleOption>, IReadOnlyList<ChannelColumn>, MapPreview> preview,
        Action<IReadOnlyCollection<ChannelBinding>> apply) : this()
    {
        (_channels, _modules, _columns, _preview, _apply) = (channels, modules, columns, preview, apply);
        Scope.Text = scope;
        ToolTip.SetTip(Scope, scope);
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
