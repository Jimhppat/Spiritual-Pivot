using SpiritualPivot.Kernel.Auth;

namespace SpiritualPivot.Application.Auth;

/// <summary>本机记住的上次登录状态。</summary>
public readonly record struct LoginCacheEntry(
    string? LastUsername,
    bool RememberPassword,
    string? RememberToken);

/// <summary>打开登录窗口时的初始填充信息。</summary>
public sealed record LoginPrompt(
    IReadOnlyList<UserAccount> Users,
    string InitialUsername,
    bool RememberPassword,
    bool HasRememberedToken);

/// <summary>本机登录缓存读写端口。</summary>
public interface ILoginCache
{
    LoginCacheEntry Load();
    void Save(LoginCacheEntry entry);
}

/// <summary>离线多账号存储与凭证核验端口。</summary>
public interface IUserStore
{
    IReadOnlyList<UserAccount> ListUsers();
    UserAccount? FindByUsername(string username);
    UserAccount AuthenticatePassword(string username, string? password);
    UserAccount? TryAuthenticateToken(string username, string rememberToken);
    string? IssueRememberToken(Guid userId);
    void ClearRememberToken(Guid userId);
    UserAccount CreateUser(string username, UserRole role, string? password);
    UserAccount UpdateUser(Guid userId, string username, UserRole role, bool changePassword, string? newPassword);
    void DeleteUser(Guid userId);
}
