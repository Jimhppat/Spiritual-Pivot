using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SpiritualPivot.Desktop.Views;

/// <summary>填写每个产品位几个通道，返回该数量，取消时为空。</summary>
public partial class BatchCreateDialog : Window
{
    // 只防误输入，不是产品位的通道上限。
    private const int MaxInput = 99;
    private readonly Func<int, (int Positions, int Channels)>? _count;

    public BatchCreateDialog() => InitializeComponent();

    /// <param name="count">按每位几个算出涉及的产品位和新增数。</param>
    internal BatchCreateDialog(string scope, Func<int, (int Positions, int Channels)> count) : this()
    {
        _count = count;
        Scope.Text = scope;
        ShowResult();
        Opened += (_, _) =>
        {
            Count.Focus();
            Count.SelectAll();
        };
    }

    private int? Value => int.TryParse(Count.Text, out var value) && value is >= 1 and <= MaxInput ? value : null;

    private void OnCountChanged(object? sender, TextChangedEventArgs e) => ShowResult();

    private void ShowResult()
    {
        if (_count is null) return;
        var (positions, channels) = Value is { } value ? _count(value) : default;
        Status.Text = Value is null ? $"请填写 1 至 {MaxInput} 的整数。"
            : channels == 0 ? "范围内的产品位都已有这么多通道。" : $"将为 {positions} 个产品位新增 {channels} 个通道。";
        ApplyButton.IsEnabled = channels > 0;
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e) => Close(Value);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
