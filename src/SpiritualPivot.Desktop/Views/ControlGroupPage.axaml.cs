using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class ControlGroupPage : ContentPage
{
    public event EventHandler? NavigateToTopologyRequested;

    public event EventHandler? SaveRequested;

    public ControlGroupPage()
    {
        InitializeComponent();
        // 节点复选框的点击冒泡到节点树统一处理，展开箭头等其他按钮不响应。
        NodeTree.AddHandler(Button.ClickEvent, OnNodeTreeClick);
    }

    private ControlGroupPageViewModel? ViewModel => DataContext as ControlGroupPageViewModel;

    private MainWindow? Owner => TopLevel.GetTopLevel(this) as MainWindow;

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);

    private void OnSaveClick(object? sender, RoutedEventArgs e) =>
        SaveRequested?.Invoke(this, EventArgs.Empty);

    private void OnCreateGroupClick(object? sender, RoutedEventArgs e) =>
        Run("无法新建控制组", vm => vm.CreateGroup());

    private void OnRenameGroupClick(object? sender, RoutedEventArgs e) =>
        Run("无法修改控制组名称", vm => vm.RenameSelectedGroup());

    private void OnGroupNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Run("无法修改控制组名称", vm => vm.RenameSelectedGroup());
    }

    private async void OnDeleteGroupClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedGroup: { } group } || Owner is not { } owner) return;
        if (group.MemberCount > 0 &&
            !await ProjectDialog.ConfirmAsync(owner, "删除控制组", $"{group.Name}\n\n删除后组内节点不再属于任何控制组。", "删除"))
            return;

        Run("无法删除控制组", vm => vm.DeleteSelectedGroup());
    }

    private void OnNodeTreeClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not CheckBox { DataContext: ControlGroupNodeViewModel node } checkBox) return;
        Run("无法调整控制组", vm => vm.SetMembership(node, checkBox.IsChecked == true));
        // 以编辑会话中的实际结果为准，失败时复选框回到原状态。
        checkBox.SetCurrentValue(ToggleButton.IsCheckedProperty, node.IsChecked);
    }

    private void Run(string title, Action<ControlGroupPageViewModel> action)
    {
        if (ViewModel is not { } vm) return;
        try
        {
            action(vm);
        }
        catch (Exception ex)
        {
            Owner?.ProjectError.Show(title, ex.Message);
        }
    }
}
