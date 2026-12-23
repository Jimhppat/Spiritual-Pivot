using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class NewProjectDialog : Window
{
    private readonly NewProjectViewModel _viewModel;

    public NewProjectDialog()
    {
        InitializeComponent();
        DataContext = _viewModel = new NewProjectViewModel();
    }

    internal sealed record ProjectSetup(string Name, RegularTopologyPlan Plan);

    internal static async Task<ProjectSetup?> ShowAsync(Window owner)
    {
        var dialog = new NewProjectDialog();
        if (owner.Screens.ScreenFromWindow(owner) is { } screen)
            dialog.MaxHeight = screen.WorkingArea.Height / screen.Scaling - 80;
        dialog.Opened += (_, _) =>
        {
            dialog.ProjectName.Focus();
        };
        return await dialog.ShowDialog<ProjectSetup?>(owner);
    }

    private void OnQuantityFocus(object? sender, RoutedEventArgs e) => (sender as TextBox)?.SelectAll();

    private void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.Plan is not { } plan || string.IsNullOrWhiteSpace(_viewModel.ProjectName)) return;
        Close(new ProjectSetup(_viewModel.ProjectName.Trim(), plan));
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
