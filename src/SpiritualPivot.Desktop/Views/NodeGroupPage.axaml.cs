using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class NodeGroupPage : ContentPage
{
    public event EventHandler? NavigateToTopologyRequested;

    public event EventHandler? SaveRequested;

    public NodeGroupPage()
    {
        InitializeComponent();
        // 树节点复选框点击冒泡到此处统一处理。
        NodeTree.AddHandler(Button.ClickEvent, OnNodeTreeClick);
    }

    private NodeGroupPageViewModel? ViewModel => DataContext as NodeGroupPageViewModel;

    private MainWindow? Owner => TopLevel.GetTopLevel(this) as MainWindow;

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);

    private void OnSaveClick(object? sender, RoutedEventArgs e) =>
        SaveRequested?.Invoke(this, EventArgs.Empty);

    private void OnCreateGroupClick(object? sender, RoutedEventArgs e) =>
        Run($"无法新建{ViewModel?.Label}", vm => vm.CreateGroup());

    private void OnRenameGroupClick(object? sender, RoutedEventArgs e) =>
        Run($"无法修改{ViewModel?.Label}名称", vm => vm.RenameSelectedGroup());

    private void OnGroupNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Run($"无法修改{ViewModel?.Label}名称", vm => vm.RenameSelectedGroup());
    }

    private async void OnDeleteGroupClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedGroup: { } group } vm || Owner is not { } owner) return;
        if (group.MemberCount > 0 &&
            !await ProjectDialog.ConfirmAsync(owner, $"删除{vm.Label}", $"{group.Name}\n\n删除后其中的节点不再属于任何{vm.Label}。", "删除"))
            return;

        Run($"无法删除{vm.Label}", vm => vm.DeleteSelectedGroup());
    }

    private void OnNodeTreeClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not CheckBox { DataContext: NodeGroupNodeViewModel node } checkBox) return;
        Run($"无法调整{ViewModel?.Label}", vm => vm.SetMembership(node, checkBox.IsChecked == true));
        // 以编辑会话中的实际结果为准，失败时复选框回到原状态。
        checkBox.SetCurrentValue(ToggleButton.IsCheckedProperty, node.IsChecked);
    }

    private void Run(string title, Action<NodeGroupPageViewModel> action)
    {
        if (ViewModel is not { } vm) return;
        try
        {
            action(vm);
        }
        catch (Exception ex)
        {
            Owner?.ProjectError.Show(title, ex);
        }
    }
}
