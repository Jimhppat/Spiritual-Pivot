using System.Diagnostics;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Kernel.Auth;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Application.Auth;

/// <summary>当前登录会话与账号管理编排。</summary>
public sealed class AuthSession
{
    private readonly IUserStore _store;
    private readonly ILoginCache _cache;
    private readonly IBlackBoxRecorder? _recorder;

    public AuthSession(IUserStore store, ILoginCache cache, IBlackBoxRecorder? recorder = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(cache);
        _store = store;
        _cache = cache;
        _recorder = recorder;
    }

    public UserAccount? CurrentUser { get; private set; }

    public event Action<UserAccount?>? CurrentUserChanged;

    public IReadOnlyList<UserAccount> ListUsers() => _store.ListUsers();

    public LoginPrompt PrepareLogin()
    {
        var users = _store.ListUsers();
        var cache = SafeLoadCache();
        UserAccount? matched = null;

        if (!string.IsNullOrWhiteSpace(cache.LastUsername))
        {
            var last = cache.LastUsername.Trim();
            matched = users.FirstOrDefault(item => UserAccount.UsernameComparer.Equals(item.Username, last));
        }

        var initial = matched?.Username
            ?? users.FirstOrDefault(item => item.IsBuiltIn)?.Username
            ?? (users.Count > 0 ? users[0].Username : UserAccount.BuiltInUsername);

        var hasToken = matched is { HasPassword: true }
            && cache.RememberPassword
            && !string.IsNullOrWhiteSpace(cache.RememberToken)
            && _store.TryAuthenticateToken(matched.Username, cache.RememberToken) is not null;

        var remember = matched is not null
            && cache.RememberPassword
            && (!matched.HasPassword || hasToken);

        return new LoginPrompt(users, initial, remember, hasToken);
    }

    public UserAccount Login(string username, string? password, bool rememberPassword, bool useRememberedToken = false)
    {
        if (string.IsNullOrWhiteSpace(username))
            throw new ArgumentException("请输入账号名称。", nameof(username));

        var normalized = username.Trim();
        UserAccount account;
        try
        {
            account = useRememberedToken
                ? AuthenticateWithCachedToken(normalized)
                : _store.AuthenticatePassword(normalized, password);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            _recorder?.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Warning, "Auth.LoginFailed",
                $"账号“{normalized}”登录失败：{ex.Message}", targetName: normalized);
            throw;
        }

        PersistRememberState(account, rememberPassword);
        var previous = CurrentUser;
        CurrentUser = account;
        RecordLoginEvent(previous, account);
        CurrentUserChanged?.Invoke(account);
        return account;
    }

    public UserAccount CreateUser(string username, UserRole role, string? password)
    {
        var created = _store.CreateUser(username, role, password);
        _recorder?.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Auth.UserCreated",
            $"新建账号“{created.Username}”（{created.RoleLabel}，{PasswordLabel(created.HasPassword)}）",
            created.Id, created.Username);
        return created;
    }

    public UserAccount UpdateUser(Guid userId, string username, UserRole role, bool changePassword, string? newPassword)
    {
        var before = _store.ListUsers().FirstOrDefault(item => item.Id == userId);
        var updated = _store.UpdateUser(userId, username, role, changePassword, newPassword);
        SyncCacheAfterUpdate(before, updated, changePassword);

        if (CurrentUser?.Id == updated.Id)
        {
            CurrentUser = updated;
            CurrentUserChanged?.Invoke(updated);
        }

        _recorder?.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Auth.UserUpdated",
            $"修改账号“{updated.Username}”（{updated.RoleLabel}，{PasswordLabel(updated.HasPassword)}）",
            updated.Id, updated.Username);
        return updated;
    }

    public void DeleteUser(Guid userId)
    {
        if (CurrentUser?.Id == userId)
            throw new InvalidOperationException("不能删除当前已登录的账号。");

        var existing = _store.ListUsers().FirstOrDefault(item => item.Id == userId)
            ?? throw new InvalidOperationException("账号不存在。");

        _store.DeleteUser(userId);
        var cache = SafeLoadCache();
        if (UserAccount.UsernameComparer.Equals(cache.LastUsername, existing.Username))
            SafeSaveCache(default);

        _recorder?.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Auth.UserDeleted",
            $"删除账号“{existing.Username}”", existing.Id, existing.Username);
    }

    private UserAccount AuthenticateWithCachedToken(string username)
    {
        var cache = SafeLoadCache();
        if (!cache.RememberPassword ||
            !UserAccount.UsernameComparer.Equals(cache.LastUsername?.Trim(), username) ||
            string.IsNullOrWhiteSpace(cache.RememberToken))
        {
            throw new InvalidOperationException("已保存的登录凭证不存在，请重新输入密码。");
        }

        return _store.TryAuthenticateToken(username, cache.RememberToken)
            ?? throw new InvalidOperationException("已保存的登录凭证已失效，请重新输入密码。");
    }

    private void PersistRememberState(UserAccount account, bool rememberPassword)
    {
        if (rememberPassword)
        {
            var token = account.HasPassword ? _store.IssueRememberToken(account.Id) : null;
            if (!account.HasPassword) _store.ClearRememberToken(account.Id);
            SafeSaveCache(new LoginCacheEntry(account.Username, true, token));
            return;
        }

        _store.ClearRememberToken(account.Id);
        SafeSaveCache(new LoginCacheEntry(account.Username, false, null));
    }

    private void SyncCacheAfterUpdate(UserAccount? before, UserAccount updated, bool changePassword)
    {
        if (before is null) return;
        var cache = SafeLoadCache();
        if (!UserAccount.UsernameComparer.Equals(cache.LastUsername?.Trim(), before.Username)) return;

        var keepRemember = cache.RememberPassword && !changePassword;
        var token = keepRemember && updated.HasPassword ? cache.RememberToken : null;
        SafeSaveCache(new LoginCacheEntry(updated.Username, keepRemember, token));
    }

    private void RecordLoginEvent(UserAccount? previous, UserAccount current)
    {
        if (previous is not null && previous.Id != current.Id)
        {
            _recorder?.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Auth.Switched",
                $"切换账号：“{previous.Username}” → “{current.Username}”（{current.RoleLabel}）",
                current.Id, current.Username);
            return;
        }

        _recorder?.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Auth.Login",
            $"账号“{current.Username}”（{current.RoleLabel}）登录系统",
            current.Id, current.Username);
    }

    private LoginCacheEntry SafeLoadCache()
    {
        try { return _cache.Load(); }
        catch (Exception ex)
        {
            Trace.TraceWarning($"读取登录缓存失败，已忽略：{ex.Message}");
            return default;
        }
    }

    private void SafeSaveCache(LoginCacheEntry entry)
    {
        try { _cache.Save(entry); }
        catch (Exception ex) { Trace.TraceWarning($"保存登录缓存失败：{ex.Message}"); }
    }

    private static string PasswordLabel(bool hasPassword) => hasPassword ? "已设密码" : "无密码";
}
