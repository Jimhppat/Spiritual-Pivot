using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class MonitorPage : ContentPage
{
    public event EventHandler? NavigateToTopologyRequested;

    public MonitorPage()
    {
        InitializeComponent();
    }

    private MonitorPageViewModel? ViewModel => DataContext as MonitorPageViewModel;

    private void OnProductClicked(object? sender, Guid productId) =>
        ViewModel?.ToggleProductSelection(productId);

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);
}
