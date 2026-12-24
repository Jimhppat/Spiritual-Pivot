using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Auth;

namespace SpiritualPivot.Desktop.Views;

public partial class UserAccountDialog : Window
{
    private enum PasswordAction { Keep, Change, Clear }

    private static readonly UserRole[] Roles = [.. UserRoleInfo.All];

    private readonly Action<string, UserRole, string?>? _create;
    private readonly Action<string, UserRole, bool, string?>? _update;
    private readonly List<PasswordAction> _passwordActions = [];

    public UserAccountDialog() => InitializeComponent();

    internal UserAccountDialog(Action<string, UserRole, string?> create) : this()
    {
        _create = create;
        InitRoleItems(UserRole.Operator);
        Opened += (_, _) => UsernameBox.Focus();
    }

    internal UserAccountDialog(UserAccountRow current, Action<string, UserRole, bool, string?> update) : this()
    {
        _update = update;
        Title = "编辑账号";
        UsernameBox.Text = current.Username;
        UsernameBox.IsEnabled = !current.IsBuiltIn;
        InitRoleItems(current.Role);
        RoleBox.IsEnabled = !current.IsBuiltIn;

        PasswordModeRow.IsVisible = true;
        InitPasswordModes(current.HasPassword);
        SyncPasswordInputs();

        Opened += (_, _) =>
        {
            if (UsernameBox.IsEnabled)
            {
                UsernameBox.Focus();
                UsernameBox.SelectAll();
            }
            else
            {
                PasswordModeBox.Focus();
            }
        };
    }

    private void InitRoleItems(UserRole selected)
    {
        RoleBox.ItemsSource = Roles.Select(UserRoleInfo.LabelOf).ToArray();
        RoleBox.SelectedIndex = Math.Max(0, Array.IndexOf(Roles, selected));
    }

    private void InitPasswordModes(bool hasPassword)
    {
        _passwordActions.Clear();
        var labels = new List<string>();

        _passwordActions.Add(PasswordAction.Keep);
        labels.Add(hasPassword ? "保持原密码" : "保持无密码");

        _passwordActions.Add(PasswordAction.Change);
        labels.Add(hasPassword ? "修改密码" : "设置密码");

        if (hasPassword)
        {
            _passwordActions.Add(PasswordAction.Clear);
            labels.Add("清空密码");
        }

        PasswordModeBox.ItemsSource = labels;
        PasswordModeBox.SelectedIndex = 0;
    }

    private PasswordAction SelectedPasswordAction =>
        _create is not null
            ? PasswordAction.Change
            : _passwordActions[Math.Clamp(PasswordModeBox.SelectedIndex, 0, _passwordActions.Count - 1)];

    private void SyncPasswordInputs()
    {
        var showInputs = SelectedPasswordAction == PasswordAction.Change;
        PasswordRow.IsVisible = showInputs;
        ConfirmRow.IsVisible = showInputs;
        if (!showInputs)
        {
            PasswordBox.Text = "";
            ConfirmBox.Text = "";
        }
    }

    private void OnInputChanged(object? sender, TextChangedEventArgs e) => Error.IsVisible = false;

    private void OnRoleChanged(object? sender, SelectionChangedEventArgs e) => Error.IsVisible = false;

    private void OnPasswordModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        Error.IsVisible = false;
        SyncPasswordInputs();
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var username = UsernameBox.Text ?? "";
            var role = Roles[Math.Clamp(RoleBox.SelectedIndex, 0, Roles.Length - 1)];
            var action = SelectedPasswordAction;

            string? password = null;
            if (action == PasswordAction.Change)
            {
                var first = PasswordBox.Text ?? "";
                var second = ConfirmBox.Text ?? "";
                if (!string.Equals(first, second, StringComparison.Ordinal))
                    throw new InvalidOperationException("两次输入的密码不一致。");
                password = string.IsNullOrEmpty(first) ? null : first;
            }

            if (_create is not null)
                _create(username, role, password);
            else
                _update?.Invoke(username, role, action != PasswordAction.Keep, password);

            Close(true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException)
        {
            Error.Text = ex.Message;
            Error.IsVisible = true;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
