using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SpiritualPivot.Desktop.Views;

public partial class ZoneParameterView : UserControl
{
    public event EventHandler? NavigateToZonesRequested;

    public ZoneParameterView() => InitializeComponent();

    private void OnNavigateZonesClick(object? sender, RoutedEventArgs e) =>
        NavigateToZonesRequested?.Invoke(this, EventArgs.Empty);
}
