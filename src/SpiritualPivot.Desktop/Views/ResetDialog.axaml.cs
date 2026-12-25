using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class ResetDialog : Window
{
    private readonly IReadOnlyList<ResetItemViewModel> _items = [];

    public ResetDialog() => InitializeComponent();

    internal ResetDialog(IReadOnlyList<ResetItemViewModel> items) : this() => ResetItems.ItemsSource = _items = items;

    private async void OnResetClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ResetItemViewModel item }) return;
        CloseButton.IsEnabled = false;
        await item.RunAsync();
        CloseButton.IsEnabled = _items.All(other => other.IsIdle);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    // 写回 0 之前不能关闭，避免信号停在 1。
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_items.Any(item => !item.IsIdle)) e.Cancel = true;
    }
}
