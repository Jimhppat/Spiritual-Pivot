using System.Security.Cryptography;

namespace SpiritualPivot.Persistence.Auth;

/// <summary>PBKDF2 密码加盐哈希与免密令牌核验。</summary>
internal static class PasswordHasher
{
    public const int SaltSize = 16;
    public const int HashSize = 32;
    public const int TokenSize = 32;
    public const int MaxPasswordLength = 128;
    private const int Iterations = 100_000;

    public static string? NormalizePassword(string? password)
    {
        if (string.IsNullOrEmpty(password)) return null;
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("密码不能只包含空白字符；若不设密码请留空。", nameof(password));
        if (password.Length > MaxPasswordLength)
            throw new ArgumentException($"密码长度不能超过 {MaxPasswordLength} 个字符。", nameof(password));

        foreach (var ch in password)
        {
            if (char.IsControl(ch))
                throw new ArgumentException("密码不能包含换行或控制字符。", nameof(password));
        }

        return password;
    }

    public static (byte[] Hash, byte[] Salt) HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashSize);
        return (hash, salt);
    }

    public static bool VerifyPassword(string password, byte[]? expectedHash, byte[]? salt)
    {
        if (expectedHash is not { Length: HashSize } || salt is not { Length: SaltSize }) return false;
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashSize);
        return CryptographicOperations.FixedTimeEquals(actual, expectedHash);
    }

    public static (string Token, byte[] TokenHash) CreateRememberToken()
    {
        var raw = RandomNumberGenerator.GetBytes(TokenSize);
        return (Convert.ToBase64String(raw), SHA256.HashData(raw));
    }

    public static bool VerifyRememberToken(string? token, byte[]? expectedHash)
    {
        if (string.IsNullOrWhiteSpace(token) || expectedHash is not { Length: HashSize }) return false;
        Span<byte> raw = stackalloc byte[TokenSize];
        if (!Convert.TryFromBase64String(token.Trim(), raw, out var written) || written != TokenSize) return false;
        Span<byte> actual = stackalloc byte[HashSize];
        SHA256.HashData(raw, actual);
        return CryptographicOperations.FixedTimeEquals(actual, expectedHash);
    }
}
