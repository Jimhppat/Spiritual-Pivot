using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SpiritualPivot.Desktop.Controls;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class UserManagementView : UserControl
{
    public UserManagementView() => InitializeComponent();

    internal ProjectErrorToast? ErrorToast { get; set; }

    private UserManagementViewModel? ViewModel => DataContext as UserManagementViewModel;
    private Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window;

    private async void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || OwnerWindow is not { } owner) return;
        ErrorToast?.Dismiss();
        var dialog = new UserAccountDialog((username, role, password) => vm.Create(username, role, password));
        await dialog.ShowDialog(owner);
    }

    private async void OnEditClick(object? sender, RoutedEventArgs e) => await EditSelectedAsync();

    private async void OnUserDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is null) return;
        await EditSelectedAsync();
    }

    private async Task EditSelectedAsync()
    {
        if (ViewModel is not { SelectedItem: { } current } vm || OwnerWindow is not { } owner) return;
        ErrorToast?.Dismiss();
        var dialog = new UserAccountDialog(
            current,
            (username, role, changePassword, password) => vm.Update(current, username, role, changePassword, password));
        await dialog.ShowDialog(owner);
    }

    private async void OnSwitchClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedItem: { } target } vm || OwnerWindow is not { } owner) return;
        ErrorToast?.Dismiss();
        try
        {
            if (await new LoginWindow(vm.PrepareSwitch(target)).ShowDialog<bool>(owner)) vm.Reload();
        }
        catch (Exception ex)
        {
            ErrorToast?.Show("切换账号失败", ex);
        }
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedItem: { } current } vm || OwnerWindow is not { } owner) return;
        ErrorToast?.Dismiss();
        if (!await ProjectDialog.ConfirmAsync(
                owner,
                "删除账号",
                $"确定删除账号“{current.Username}”（{current.RoleText}）吗？",
                "删除"))
        {
            return;
        }

        try
        {
            vm.Delete(current);
        }
        catch (Exception ex)
        {
            ErrorToast?.Show("删除账号失败", ex);
        }
    }
}
