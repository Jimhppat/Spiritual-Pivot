using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class PartitionPage : ContentPage
{
    public event EventHandler? NavigateToTopologyRequested;

    public event EventHandler? SaveRequested;

    public PartitionPage()
    {
        InitializeComponent();
        // 节点和点位的复选框点击冒泡到此处统一处理。
        SectionHost.AddHandler(Button.ClickEvent, OnMemberClick);
    }

    // 当前显示的一段：控制组或温区。
    private NodeGroupSectionViewModel? ViewModel => (DataContext as PartitionPageViewModel)?.Current;

    private MainWindow? Owner => TopLevel.GetTopLevel(this) as MainWindow;

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);

    private void OnSaveClick(object? sender, RoutedEventArgs e) =>
        SaveRequested?.Invoke(this, EventArgs.Empty);

    private void OnCreateGroupClick(object? sender, RoutedEventArgs e) =>
        Run($"无法新建{ViewModel?.Label}", vm => vm.CreateGroup());

    private void OnCreateChildClick(object? sender, RoutedEventArgs e) =>
        Run($"无法新建下级{ViewModel?.Label}", vm => vm.CreateChild());

    private void OnMoveClick(object? sender, RoutedEventArgs e) =>
        Run($"无法移动{ViewModel?.Label}", vm => vm.MoveSelected());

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
        try
        {
            if (vm.IsBranch)
            {
                owner.ProjectError.Show($"无法删除{vm.Label}", new InvalidOperationException($"请先移出下级{vm.Label}。"));
                return;
            }
            var bound = vm.HasBoundPoints;
            if ((group.MemberCount > 0 || bound) &&
                !await ProjectDialog.ConfirmAsync(owner, $"删除{vm.Label}", $"{group.Name}\n\n删除后其中的节点不再属于任何{vm.Label}。{(bound ? "绑定的点位会保留，变为未绑定。" : "")}", "删除"))
                return;
            if (ViewModel?.SelectedGroup?.Id != group.Id) return;

            Run($"无法删除{vm.Label}", current => current.DeleteSelectedGroup());
        }
        catch (Exception ex) { owner.ProjectError.Show($"无法删除{vm.Label}", ex); }
    }

    private void OnMemberClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not CheckBox checkBox) return;
        var include = checkBox.IsChecked == true;
        switch (checkBox.DataContext)
        {
            case NodeGroupNodeViewModel node:
                Run($"无法调整{ViewModel?.Label}", vm => vm.SetMembership(node, include));
                // 以编辑会话中的实际结果为准，失败时复选框回到原状态。
                checkBox.SetCurrentValue(ToggleButton.IsCheckedProperty, node.IsChecked);
                break;
            case ZonePointRow row:
                Run("无法绑定点位", vm => vm.Points?.SetBinding(row, include));
                checkBox.SetCurrentValue(ToggleButton.IsCheckedProperty, row.IsChecked);
                break;
        }
    }

    private void OnPointRoleChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { DataContext: ZonePointRow row } comboBox) return;
        var next = comboBox.SelectedIndex;
        if (next < 0 || next == row.SelectedRoleIndex) return;
        Run("无法修改接触器类型", vm => vm.Points?.SetContactorRole(row, next));
        comboBox.SetCurrentValue(SelectingItemsControl.SelectedIndexProperty, row.SelectedRoleIndex);
    }

    private void Run(string title, Action<NodeGroupSectionViewModel> action)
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
