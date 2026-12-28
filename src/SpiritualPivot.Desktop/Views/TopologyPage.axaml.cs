using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.Views;

public partial class TopologyPage : ContentPage
{
    public TopologyPage()
    {
        InitializeComponent();
    }

    private MainWindow Owner => (MainWindow)TopLevel.GetTopLevel(this)!;
    private TopologyPageViewModel ViewModel => (TopologyPageViewModel)DataContext!;

    private async void OnNewProjectClick(object? sender, RoutedEventArgs e)
    {
        var directory = Owner.ProjectDirectory;
        var setup = await NewProjectDialog.ShowAsync(Owner);
        if (setup is null || !await CanLeaveProjectAsync(Owner)) return;
        Owner.ProjectError.Dismiss();
        try
        {
            await ViewModel.LoadAsync(() => TopologyProject.Create(directory, setup.Name, setup.Plan));
            AppLog.For("项目").Information("已新建项目：{Path}", (ViewModel.Project as TopologyProject)?.DatabaseFilePath);
        }
        catch (Exception ex)
        {
            Owner.ProjectError.Show("新建项目失败", ex);
        }
    }

    private async void OnOpenProjectClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var path = await ProjectDialog.PickProjectAsync(Owner, "打开项目", Owner.ProjectDirectory);
            if (path is null || !await CanLeaveProjectAsync(Owner)) return;
            await OpenProjectAsync(() => path, "无法打开项目");
        }
        catch (Exception ex)
        {
            Owner.ProjectError.Show("打开项目失败", ex);
        }
    }

    internal async Task OpenProjectAsync(Func<string?> getPath, string title)
    {
        Owner.ProjectError.Dismiss();
        string? path = null;
        string? error = null;
        await ViewModel.LoadAsync(() =>
        {
            path = getPath();
            if (path is null) return null;
            TopologyProject.TryOpen(path, out var project, out error);
            return project;
        });
        if (error is not null) Owner.ProjectError.Show($"{title} · {Path.GetFileName(path)}", error);
        else if (path is not null) AppLog.For("项目").Information("已打开项目：{Path}", path);
    }

    private async void OnSaveProjectClick(object? sender, RoutedEventArgs e) => await TrySaveAsync(Owner);

    private async void OnBarcodeSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasProject || ViewModel.IsBusy || ViewModel.HasPendingCount) return;
        await new BarcodeSettingsDialog(ViewModel).ShowDialog(Owner);
    }

    private async void OnGenerateTopologyClick(object? sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanGenerateTopology) return;
        var dialog = new RegularTopologyDialog(ViewModel);
        if (Owner.Screens.ScreenFromWindow(Owner) is { } screen)
            dialog.MaxHeight = screen.WorkingArea.Height / screen.Scaling - 80;
        await dialog.ShowDialog(Owner);
    }

    private async void OnFixtureLayoutClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { IsBusy: false, HasPendingCount: false, HasFixtureHolders: true, Editor: { } editor, SelectedNode: { } node })
            return;
        try
        {
            if (await FixtureLayoutDialog.ShowAsync(Owner, new FixtureLayoutViewModel(editor, node)) is { } plan)
                ViewModel.RebuildFixtures(plan);
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(Owner, "设置治具失败", ex);
        }
    }

    internal async Task<bool> TrySaveAsync(Window owner)
    {
        try
        {
            if (ViewModel.HasPendingCount &&
                !await ViewModel.ApplyAsync(message => ProjectDialog.ConfirmReductionAsync(owner, message)))
                return false;

            await ViewModel.SaveAsync();
            return !ViewModel.HasUnsavedChanges;
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(owner, "保存项目失败", ex);
            return false;
        }
    }

    internal async Task<bool> CanLeaveProjectAsync(Window owner)
    {
        if (!ViewModel.HasUnsavedChanges) return true;
        var choice = await ProjectDialog.AskToSaveAsync(owner, ViewModel.ProjectName);
        if (choice != ProjectDialog.Choice.Discard)
            return choice == ProjectDialog.Choice.Accept && await TrySaveAsync(owner);

        // 放弃修改时同步丢弃整个编辑快照。
        try
        {
            await ViewModel.LoadAsync(() => ViewModel.Project);
            return true;
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(owner, "无法还原项目", ex);
            return false;
        }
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
