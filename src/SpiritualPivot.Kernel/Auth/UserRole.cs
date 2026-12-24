namespace SpiritualPivot.Kernel.Auth;

/// <summary>系统内置角色级别。</summary>
public enum UserRole
{
    Operator = 1,
    Technician = 2,
    Engineer = 3,
    Developer = 4
}

public static class UserRoleInfo
{
    public static IReadOnlyList<UserRole> All { get; } =
    [
        UserRole.Operator,
        UserRole.Technician,
        UserRole.Engineer,
        UserRole.Developer
    ];

    public static bool IsDefined(UserRole role) =>
        role is UserRole.Operator or UserRole.Technician or UserRole.Engineer or UserRole.Developer;

    public static string LabelOf(UserRole role) => role switch
    {
        UserRole.Operator => "操作员",
        UserRole.Technician => "技术员",
        UserRole.Engineer => "工程师",
        UserRole.Developer => "开发者",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "未知的角色级别。")
    };
}
