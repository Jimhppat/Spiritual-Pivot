using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Desktop.Views;

/// <summary>为范围内的通道选择功能，返回有变化的通道，取消时为空。</summary>
public partial class ChannelFunctionDialog : Window
{
    private readonly FunctionChoice[] _choices = [];
    private readonly Func<IReadOnlyDictionary<Guid, ChannelFunction>, int>? _countReleased;

    public ChannelFunctionDialog() => InitializeComponent();

    /// <param name="channels">范围内的通道，不能为空。</param>
    /// <param name="countReleased">算出会解除几个映射。</param>
    internal ChannelFunctionDialog(string scope, IReadOnlyList<ChannelTwin> channels,
        Func<IReadOnlyDictionary<Guid, ChannelFunction>, int> countReleased) : this()
    {
        _countReleased = countReleased;
        Scope.Text = scope;
        ChoiceList.ItemsSource = _choices = FunctionChoice.Create(channels);
        foreach (var choice in _choices) choice.Changed += ShowResult;
        ShowResult();
    }

    private void ShowResult()
    {
        var changes = FunctionChoice.ChangesOf(_choices);
        var released = _countReleased?.Invoke(changes) ?? 0;
        Status.Text = changes.Count == 0 ? "没有修改" : released == 0 ? $"将修改 {changes.Count} 个通道。"
            : $"将修改 {changes.Count} 个通道，其中 {released} 个的模块做不了新功能，映射会解除。";
        ApplyButton.IsEnabled = changes.Count > 0;
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e) => Close(FunctionChoice.ChangesOf(_choices));
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
