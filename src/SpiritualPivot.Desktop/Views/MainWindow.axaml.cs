using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SpiritualPivot.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void OnDrawerOpened(object? sender, RoutedEventArgs e) => TopologyButton.Focus();

    private void OnDrawerClosed(object? sender, RoutedEventArgs e) => DrawerToggle.Focus();

    private void OnTopologyClick(object? sender, RoutedEventArgs e)
    {
        MainContent.Content ??= new TopologyPage();
        TopologyButton.Classes.Set("current", true);
        MainContent.IsPaneOpen = false;
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        MainContent.IsPaneOpen = false;
        await new SettingsWindow().ShowDialog(this);
    }
}
