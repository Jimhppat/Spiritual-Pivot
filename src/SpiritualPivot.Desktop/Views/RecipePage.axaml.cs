using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class RecipePage : ContentPage
{
    private static readonly FilePickerFileType BurnInFileType =
        new("老化测试配方") { Patterns = [$"*{IBurnInRecipeStore.Extension}"] };

    public RecipePage() => InitializeComponent();

    private RecipePageViewModel ViewModel => (RecipePageViewModel)DataContext!;
    private MainWindow Owner => (MainWindow)TopLevel.GetTopLevel(this)!;

    private async void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new RecipeDialog((fileName, name, productName) => ViewModel.Create(fileName, name, productName));
        await dialog.ShowDialog(Owner);
    }

    private async void OnEditClick(object? sender, RoutedEventArgs e) => await EditSelectedAsync();

    private async void OnRecipeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is null) return;
        await EditSelectedAsync();
    }

    private async Task EditSelectedAsync()
    {
        if (ViewModel.SelectedItem is not { } current) return;
        var dialog = new RecipeDialog(current, (name, productName) => ViewModel.Update(current, name, productName));
        await dialog.ShowDialog(Owner);
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedItem is not { } current) return;
        if (!await ProjectDialog.ConfirmAsync(
                Owner,
                "删除配方",
                $"确定删除配方“{current.Name}”（{current.FileName}）吗？",
                "删除"))
        {
            return;
        }

        try
        {
            ViewModel.Delete(current);
        }
        catch (Exception ex)
        {
            Owner.ProjectError.Show("删除配方失败", ex);
        }
    }

    private async void OnLoadScriptClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            using var start = await Owner.StorageProvider.TryGetFolderFromPathAsync(ViewModel.RecipeDirectory);
            var files = await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "装载老化配方脚本",
                FileTypeFilter = [BurnInFileType],
                SuggestedStartLocation = start,
                AllowMultiple = false
            });
            if (files.Count == 0) return;
            using var file = files[0];
            if (file.TryGetLocalPath() is not { } path)
            {
                Owner.ProjectError.Show("无法装载配方", "请选择本地 .burnin 配方文件。");
                return;
            }

            ViewModel.LoadScript(path);
        }
        catch (Exception ex)
        {
            Owner.ProjectError.Show("装载配方脚本失败", ex);
        }
    }

    private void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            ViewModel.Reload();
        }
        catch (Exception ex)
        {
            Owner.ProjectError.Show("刷新配方列表失败", ex);
        }
    }
}
