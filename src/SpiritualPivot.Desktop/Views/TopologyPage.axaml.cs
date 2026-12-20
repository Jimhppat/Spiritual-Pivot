using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class TopologyPage : ContentPage
{
    public TopologyPage()
    {
        InitializeComponent();
    }

    private async void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TopologyPageViewModel vm || TopLevel.GetTopLevel(this) is not Window owner)
            return;

        try
        {
            await vm.ApplyAsync(message => ProjectDialog.ConfirmReductionAsync(owner, message));
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(owner, "应用数量失败", ex);
        }
    }
}
