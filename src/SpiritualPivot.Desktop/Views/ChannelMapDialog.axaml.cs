using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

/// <summary>为一个通道选择模块和路号。</summary>
public partial class ChannelMapDialog : Window
{
    private readonly ChannelItem _channel = null!;
    private readonly IReadOnlyList<ModuleOption> _modules = [];
    private readonly Action<ChannelBinding> _apply = null!;

    public ChannelMapDialog() => InitializeComponent();

    /// <param name="modules">能做该功能的模块，不能为空。</param>
    /// <param name="apply">确定时调用，不能映射时抛出异常。</param>
    internal ChannelMapDialog(ChannelItem channel, IReadOnlyList<ModuleOption> modules, Action<ChannelBinding> apply) : this()
    {
        (_channel, _modules, _apply) = (channel, modules, apply);
        ChannelName.Text = channel.Name;
        Function.Text = channel.Function;
        Module.ItemsSource = modules.Select(module => module.Name).ToArray();
        // 已映射的选中原模块，否则选第一个有空闲路的。
        var index = modules.ToList().FindIndex(module => module.DeviceId == channel.Binding?.DeviceId);
        if (index < 0) index = modules.ToList().FindIndex(module => module.FreeLine is not null);
        Module.SelectedIndex = Math.Max(0, index);
        Module.SelectionChanged += (_, _) => ShowLines();
        ShowLines();
    }

    private void ShowLines()
    {
        var module = _modules[Module.SelectedIndex];
        Modes.Text = module.ModesOf(_channel.Channel.Function);
        var own = module.DeviceId == _channel.Binding?.DeviceId ? _channel.Binding.Line : (int?)null;
        Line.ItemsSource = Enumerable.Range(1, module.Module.LineCount).Select(line => new ComboBoxItem
        {
            Content = line != own && module.Occupied.TryGetValue(line, out var user) ? $"第 {line} 路  ·  {user}" : $"第 {line} 路",
            IsEnabled = line == own || !module.Occupied.ContainsKey(line)
        }).ToArray();
        // 型号变小后，原来的路可能已不存在。
        var selected = own <= module.Module.LineCount ? own : module.FreeLine;
        Line.SelectedIndex = (selected ?? 0) - 1;
        ApplyButton.IsEnabled = selected is not null;
        ShowError(selected is null ? "该模块没有空闲的路。" : null);
    }

    private void ShowError(string? message) => (Error.Text, Error.IsVisible) = (message, message is not null);

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _apply(new(_channel.Channel.Id, _modules[Module.SelectedIndex].DeviceId, Line.SelectedIndex + 1));
            Close();
        }
        catch (InvalidOperationException ex) { ShowError(ex.Message); }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
