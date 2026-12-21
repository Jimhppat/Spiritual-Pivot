using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.Views;

public partial class TopologyPage : ContentPage
{
    public TopologyPage()
    {
        InitializeComponent();
    }

    private Window Owner => (Window)TopLevel.GetTopLevel(this)!;
    private TopologyPageViewModel ViewModel => (TopologyPageViewModel)DataContext!;

    private async void OnNewProjectClick(object? sender, RoutedEventArgs e)
    {
        var name = await ProjectDialog.GetProjectNameAsync(Owner);
        if (name is not null)
            await SwitchProjectAsync(() => TopologyProject.Create(ProjectDialog.ProjectDirectory, name));
    }

    private async void OnOpenProjectClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var path = await ProjectDialog.PickProjectAsync(Owner, "打开项目");
            if (path is not null)
                await SwitchProjectAsync(() => TopologyProject.Open(path));
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(Owner, "打开项目失败", ex);
        }
    }

    private async Task SwitchProjectAsync(Func<ITopologyProject> open)
    {
        if (!await CanLeaveProjectAsync()) return;
        try
        {
            await ViewModel.LoadAsync(open);
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(Owner, "无法载入项目", ex);
        }
    }

    private async void OnSaveProjectClick(object? sender, RoutedEventArgs e) => await TrySaveAsync();

    private async void OnGenerateTopologyClick(object? sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanGenerateTopology) return;
        var dialog = new RegularTopologyDialog(ViewModel);
        if (Owner.Screens.ScreenFromWindow(Owner) is { } screen)
            dialog.MaxHeight = screen.WorkingArea.Height / screen.Scaling - 80;
        await dialog.ShowDialog(Owner);
    }

    private async Task<bool> TrySaveAsync()
    {
        try
        {
            if (ViewModel.HasPendingCount &&
                !await ViewModel.ApplyAsync(message => ProjectDialog.ConfirmReductionAsync(Owner, message)))
                return false;

            await ViewModel.SaveAsync();
            return !ViewModel.HasUnsavedChanges;
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(Owner, "保存项目失败", ex);
            return false;
        }
    }

    internal async Task<bool> CanLeaveProjectAsync()
    {
        if (!ViewModel.HasUnsavedChanges) return true;
        var choice = await ProjectDialog.AskToSaveAsync(Owner, ViewModel.ProjectName);
        return choice == ProjectDialog.Choice.Discard ||
               choice == ProjectDialog.Choice.Accept && await TrySaveAsync();
    }

    private async void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.ApplyAsync(message => ProjectDialog.ConfirmReductionAsync(Owner, message));
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(Owner, "应用数量失败", ex);
        }
    }
}
