using System.ComponentModel;
using SpiritualPivot.Application.Auth;
using SpiritualPivot.Kernel.Auth;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>启动登录与运行期切换账号的视图模型。</summary>
internal sealed class LoginViewModel : INotifyPropertyChanged
{
    private readonly AuthSession _session;
    private readonly string _initialTokenUsername;
    private readonly bool _hadInitialToken;
    private bool _passwordEdited;

    public LoginViewModel(AuthSession session, bool isSwitchMode = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        IsSwitchMode = isSwitchMode;

        var prompt = session.PrepareLogin();
        Accounts = prompt.Users;
        _initialTokenUsername = prompt.InitialUsername;
        _hadInitialToken = prompt.HasRememberedToken;
        Username = prompt.InitialUsername;
        RememberPassword = prompt.RememberPassword;
        UseRememberedToken = prompt.HasRememberedToken;
    }

    public bool IsSwitchMode { get; }
    public string WindowTitle => IsSwitchMode ? "切换账号" : "登录";
    public string CancelText => IsSwitchMode ? "取消" : "退出";

    public IReadOnlyList<UserAccount> Accounts { get; }
    public bool HasAccounts => Accounts.Count > 0;

    public string Username
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            ErrorMessage = null;
            RefreshTokenState();
            Notify(nameof(Username));
            Notify(nameof(CanLogin));
            Notify(nameof(PasswordPlaceholder));
        }
    } = "";

    public string Password
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            ErrorMessage = null;
            if (!string.IsNullOrEmpty(value)) _passwordEdited = true;
            RefreshTokenState();
            Notify(nameof(Password));
            Notify(nameof(PasswordPlaceholder));
        }
    } = "";

    public bool RememberPassword
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            ErrorMessage = null;
            RefreshTokenState();
            Notify(nameof(RememberPassword));
            Notify(nameof(PasswordPlaceholder));
        }
    }

    public bool UseRememberedToken
    {
        get;
        private set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(UseRememberedToken));
            Notify(nameof(PasswordPlaceholder));
        }
    }

    public string? ErrorMessage
    {
        get;
        private set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(ErrorMessage));
            Notify(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool CanLogin => !string.IsNullOrWhiteSpace(Username);

    public string PasswordPlaceholder
    {
        get
        {
            if (UseRememberedToken) return "已记住密码";
            return FindMatchedAccount() is { HasPassword: false } ? "未设密码，留空登录" : "";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SelectAccount(UserAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        _passwordEdited = false;
        Password = "";
        Username = account.Username;
        RefreshTokenState();
    }

    public bool TryLogin(out UserAccount? loggedIn)
    {
        ErrorMessage = null;
        var usedToken = UseRememberedToken;
        try
        {
            loggedIn = _session.Login(Username, Password, RememberPassword, usedToken);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            if (usedToken)
            {
                _passwordEdited = true;
                UseRememberedToken = false;
            }

            ErrorMessage = ex.Message;
            loggedIn = null;
            return false;
        }
    }

    private UserAccount? FindMatchedAccount()
    {
        if (string.IsNullOrWhiteSpace(Username)) return null;
        var trimmed = Username.Trim();
        return Accounts.FirstOrDefault(item => UserAccount.UsernameComparer.Equals(item.Username, trimmed));
    }

    private void RefreshTokenState()
    {
        UseRememberedToken = _hadInitialToken
            && !_passwordEdited
            && string.IsNullOrEmpty(Password)
            && RememberPassword
            && !string.IsNullOrWhiteSpace(Username)
            && UserAccount.UsernameComparer.Equals(Username.Trim(), _initialTokenUsername);
    }

    private void Notify(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
