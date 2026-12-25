using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.Views;

/// <summary>按物理顺序把一批通道排到各模块，先预览再确定。</summary>
public partial class BatchMapDialog : Window
{
    private const string AllNames = "全部";
    private readonly IReadOnlyList<ChannelTwin> _channels = [];
    private readonly IReadOnlyList<ModuleOption> _modules = [];
    private readonly Func<IReadOnlyList<ChannelTwin>, Guid, int, MapPreview> _preview = null!;
    private readonly Action<IReadOnlyCollection<ChannelBinding>> _apply = null!;
    private MapPreview? _current;

    public BatchMapDialog() => InitializeComponent();

    /// <param name="channels">范围内的通道，按物理顺序，不能为空。</param>
    /// <param name="modules">可选模块，不能为空。</param>
    internal BatchMapDialog(string scope, IReadOnlyList<ChannelTwin> channels, IReadOnlyList<ModuleOption> modules,
        Func<IReadOnlyList<ChannelTwin>, Guid, int, MapPreview> preview, Action<IReadOnlyCollection<ChannelBinding>> apply) : this()
    {
        (_channels, _modules, _preview, _apply) = (channels, modules, preview, apply);
        Scope.Text = scope;
        ToolTip.SetTip(Scope, scope);
        ChannelFilter.ItemsSource = channels.Select(channel => channel.Name).Distinct(TopologyTree.NameComparer).Prepend(AllNames).ToArray();
        ChannelFilter.SelectedIndex = 0;
        Module.ItemsSource = modules.Select(module => module.Name).ToArray();
        Module.SelectedIndex = Math.Max(0, modules.ToList().FindIndex(module => module.FreeLine is not null));
        ShowLines();
        ShowPreview();
        ChannelFilter.SelectionChanged += (_, _) => ShowPreview();
        Module.SelectionChanged += (_, _) => ShowLines();
        Line.SelectionChanged += (_, _) => ShowPreview();
    }

    private void ShowLines()
    {
        var module = _modules[Module.SelectedIndex];
        Line.ItemsSource = Enumerable.Range(1, module.Module.LineCount).Select(line => $"第 {line} 路").ToArray();
        Line.SelectedIndex = (module.FreeLine ?? 1) - 1;
    }

    private void ShowPreview()
    {
        // 换模块时起始路会短暂没有选中项。
        if (Line.SelectedIndex < 0) return;
        // 第一项是“全部”，通道也可能叫这个名字。
        var channels = ChannelFilter.SelectedIndex == 0 ? _channels
            : [.. _channels.Where(channel => TopologyTree.NameComparer.Equals(channel.Name, (string?)ChannelFilter.SelectedItem))];
        _current = _preview(channels, _modules[Module.SelectedIndex].DeviceId, Line.SelectedIndex + 1);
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
