using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SpiritualPivot.Desktop.Views;

public partial class ConsolePage : ContentPage
{
    public event EventHandler? NavigateToTopologyRequested;

    public ConsolePage()
    {
        InitializeComponent();
    }

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);
}
