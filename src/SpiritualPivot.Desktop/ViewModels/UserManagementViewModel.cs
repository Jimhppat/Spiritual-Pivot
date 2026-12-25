using System.Collections.ObjectModel;
using System.ComponentModel;
using SpiritualPivot.Application.Auth;
using SpiritualPivot.Kernel.Auth;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>设置页中的账号列表行视图模型。</summary>
internal sealed class UserAccountRow(UserAccount account, bool isCurrent)
{
    public UserAccount Account => account;
    public Guid Id => account.Id;
    public string Username => account.Username;
    public UserRole Role => account.Role;
    public string RoleText => account.RoleLabel;
    public bool HasPassword => account.HasPassword;
    public string PasswordText => account.HasPassword ? "已设密码" : "无密码";
    public bool IsBuiltIn => account.IsBuiltIn;
    public bool IsCurrent => isCurrent;
    public bool CanDelete => !account.IsBuiltIn && !isCurrent;

    public string StateText => (account.IsBuiltIn, isCurrent) switch
    {
        (true, true) => "内置 · 当前登录",
        (true, false) => "内置",
        (false, true) => "当前登录",
        _ => ""
    };
}

/// <summary>设置页多账号增删改密的视图模型。</summary>
internal sealed class UserManagementViewModel : INotifyPropertyChanged
{
    private readonly AuthSession _session;

    public UserManagementViewModel(AuthSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        Reload();
    }

    public ObservableCollection<UserAccountRow> Items { get; } = [];

    public UserAccountRow? SelectedItem
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            Notify(nameof(SelectedItem));
            Notify(nameof(HasSelection));
            Notify(nameof(CanDelete));
            Notify(nameof(CanSwitch));
        }
    }

    public bool HasSelection => SelectedItem is not null;
    public bool CanDelete => SelectedItem is { CanDelete: true };
    public bool CanSwitch => SelectedItem is { IsCurrent: false };
    public string StatusText => $"共 {Items.Count} 个账号";

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Reload(Guid? selectId = null)
    {
        var targetId = selectId ?? SelectedItem?.Id;
        var currentId = _session.CurrentUser?.Id;
        Items.Clear();

        UserAccountRow? matched = null;
        foreach (var account in _session.ListUsers())
        {
            var row = new UserAccountRow(account, account.Id == currentId);
            Items.Add(row);
            if (row.Id == targetId) matched = row;
        }

        SelectedItem = matched ?? (Items.Count > 0 ? Items[0] : null);
        Notify(nameof(StatusText));
    }

    public UserAccount Create(string username, UserRole role, string? password)
    {
        var created = _session.CreateUser(username, role, password);
        Reload(created.Id);
        return created;
    }

    public UserAccount Update(UserAccountRow row, string username, UserRole role, bool changePassword, string? newPassword)
    {
        ArgumentNullException.ThrowIfNull(row);
        var updated = _session.UpdateUser(row.Id, username, role, changePassword, newPassword);
        Reload(updated.Id);
        return updated;
    }

    public void Delete(UserAccountRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        _session.DeleteUser(row.Id);
        Reload();
    }

    /// <summary>为切换到指定账号准备登录框。</summary>
    public LoginViewModel PrepareSwitch(UserAccountRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var login = new LoginViewModel(_session, isSwitchMode: true);
        login.SelectAccount(row.Account);
        return login;
    }

    private void Notify(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
