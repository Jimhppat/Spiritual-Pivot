using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class FlowsPage : ContentPage
{
    public FlowsPage()
    {
        InitializeComponent();
        Editor.SaveRequested += async (_, _) => await SaveEditorAsync(Owner);
        Editor.BackRequested += async (_, _) => { if (await CanLeaveEditorAsync(Owner)) ViewModel.CloseEditor(); };
    }

    private FlowsPageViewModel ViewModel => (FlowsPageViewModel)DataContext!;
    private MainWindow Owner => (MainWindow)TopLevel.GetTopLevel(this)!;

    private async void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        var isCreated = false;
        var dialog = new FlowDialog((fileName, name) =>
        {
            ViewModel.Create(fileName, name);
            isCreated = true;
        });
        await dialog.ShowDialog(Owner);
        if (isCreated) EditSelected();
    }

    private void OnEditClick(object? sender, RoutedEventArgs e) => EditSelected();

    private void OnFlowDoubleTapped(object? sender, TappedEventArgs e)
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
            Owner.ProjectError.Show("不能编辑测试流程", ex);
        }
    }

    /// <summary>离开编辑页或关闭程序前，询问是否保存。</summary>
    internal async Task<bool> CanLeaveEditorAsync(MainWindow owner)
    {
        if (ViewModel.Editor is not { IsDirty: true } editor) return true;
        return await ProjectDialog.AskToSaveAsync(owner, editor.Document.Flow.Name) switch
        {
            ProjectDialog.Choice.Accept => await SaveEditorAsync(owner),
            ProjectDialog.Choice.Discard => true,
            _ => false
        };
    }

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
            owner.ProjectError.Show("保存测试流程失败", ex);
            return false;
        }
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedItem is not { } current) return;
        if (!await ProjectDialog.ConfirmAsync(
                Owner,
                "删除测试流程",
                $"确定删除测试流程“{current.Name}”（{current.FileName}）吗？",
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
            Owner.ProjectError.Show("删除测试流程失败", ex);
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
            Owner.ProjectError.Show("刷新测试流程列表失败", ex);
        }
    }
}
