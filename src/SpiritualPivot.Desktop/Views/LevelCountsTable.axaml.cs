using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SpiritualPivot.Desktop.Views;

/// <summary>各层级的数量表，含合计和生成说明。</summary>
public partial class LevelCountsTable : UserControl
{
    public LevelCountsTable() => InitializeComponent();

    private void OnQuantityFocus(object? sender, RoutedEventArgs e) => (sender as TextBox)?.SelectAll();
}
