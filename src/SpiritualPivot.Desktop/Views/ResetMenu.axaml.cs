using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

/// <summary>“复位”按钮下方的列表，点一行复位一个。</summary>
public partial class ResetMenu : UserControl
{
    public ResetMenu() => InitializeComponent();

    private async void OnItemClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ResetViewModel reset && sender is Button { DataContext: ResetItemViewModel item }) await reset.RunAsync(item);
    }
}
