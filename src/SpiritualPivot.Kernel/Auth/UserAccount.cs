using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Kernel.Auth;

/// <summary>离线登录账号领域模型。</summary>
public sealed record UserAccount
{
    public const string BuiltInUsername = "Jimhppat";
    public const int MaxUsernameLength = 64;

    public static readonly StringComparer UsernameComparer = StringComparer.OrdinalIgnoreCase;

    public UserAccount(Guid id, string username, UserRole role, bool isBuiltIn, bool hasPassword)
    {
        if (!TopologyTree.IsValidNodeId(id))
            throw new ArgumentException($"账号标识必须是合法的 UUID v7：{id:D}。", nameof(id));
        if (!UserRoleInfo.IsDefined(role))
            throw new ArgumentOutOfRangeException(nameof(role), role, "未知的角色级别。");

        var normalized = NormalizeUsername(username);
        if (isBuiltIn)
        {
            if (!UsernameComparer.Equals(normalized, BuiltInUsername))
                throw new ArgumentException($"内置账号名称固定为 {BuiltInUsername}。", nameof(username));
            if (role != UserRole.Developer)
                throw new ArgumentException("内置账号角色固定为开发者。", nameof(role));
            normalized = BuiltInUsername;
        }

        Id = id;
        Username = normalized;
        Role = role;
        IsBuiltIn = isBuiltIn;
        HasPassword = hasPassword;
    }

    public Guid Id { get; }
    public string Username { get; }
    public UserRole Role { get; }
    public bool IsBuiltIn { get; }
    public bool HasPassword { get; }

    public string RoleLabel => UserRoleInfo.LabelOf(Role);
    public string DisplayLabel => $"{Username} · {RoleLabel}";

    public static string NormalizeUsername(string? username, string paramName = "username")
    {
        if (string.IsNullOrWhiteSpace(username))
            throw new ArgumentException("账号名称不能为空或纯空白。", paramName);

        var trimmed = username.Trim();
        if (trimmed.Length > MaxUsernameLength)
            throw new ArgumentException($"账号名称长度不能超过 {MaxUsernameLength} 个字符。", paramName);

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
                throw new ArgumentException("账号名称不能包含换行或控制字符。", paramName);
        }

        return trimmed;
    }
}
