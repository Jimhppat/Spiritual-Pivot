using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SpiritualPivot.Desktop.Views;

public partial class ControlGroupPage : ContentPage
{
    public event EventHandler? NavigateToTopologyRequested;

    public ControlGroupPage()
    {
        InitializeComponent();
    }

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);
}
