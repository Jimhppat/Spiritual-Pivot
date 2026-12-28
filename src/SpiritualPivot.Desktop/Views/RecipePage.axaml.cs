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

    public RecipePage()
    {
        InitializeComponent();
        Editor.SaveRequested += async (_, _) => await SaveEditorAsync(Owner);
        Editor.BackRequested += async (_, _) => { if (await CanLeaveEditorAsync(Owner)) ViewModel.CloseEditor(); };
    }

    private RecipePageViewModel ViewModel => (RecipePageViewModel)DataContext!;
    private MainWindow Owner => (MainWindow)TopLevel.GetTopLevel(this)!;

    private async void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        var isCreated = false;
        var dialog = new RecipeDialog(ViewModel.AvailableFlows, (fileName, name, productName, flowId) =>
        {
            ViewModel.Create(fileName, name, productName, flowId);
            isCreated = true;
        });
        await dialog.ShowDialog(Owner);
        if (isCreated) EditSelected();
    }

    private void OnEditClick(object? sender, RoutedEventArgs e) => EditSelected();

    private void OnRecipeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is null) return;
        EditSelected();
    }

    private void EditSelected()
    {
        if (ViewModel.SelectedItem is not { } current) return;
        try
        {
            ViewModel.Edit(current);
        }
        catch (Exception ex)
        {
            Owner.ProjectError.Show("不能编辑配方", ex);
        }
    }

    /// <summary>离开编辑页或关闭程序前，询问是否保存。</summary>
    internal async Task<bool> CanLeaveEditorAsync(MainWindow owner)
    {
        if (ViewModel.Editor is not { IsDirty: true } editor) return true;
        return await ProjectDialog.AskToSaveAsync(owner, editor.Document.Recipe.Name) switch
        {
            ProjectDialog.Choice.Accept => await SaveEditorAsync(owner),
            ProjectDialog.Choice.Discard => true,
            _ => false
        };
    }

    /// <returns>有错误、保存失败或取消时为 false。</returns>
    private async Task<bool> SaveEditorAsync(MainWindow owner)
    {
        if (ViewModel.Editor is not { } editor) return true;
        try
        {
            if (!editor.Check()) return false;
            return (!ViewModel.IsEditedFileChanged || await ProjectDialog.ConfirmAsync(owner, "文件已被修改",
                $"“{editor.Document.FileName}”打开后被其他程序修改过。\n\n覆盖后，那些修改会丢失。", "覆盖")) && editor.Save();
        }
        catch (Exception ex)
        {
            owner.ProjectError.Show("保存配方失败", ex);
            return false;
        }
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
