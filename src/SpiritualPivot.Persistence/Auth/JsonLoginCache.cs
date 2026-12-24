using System.Text.Json;
using SpiritualPivot.Application.Auth;

namespace SpiritualPivot.Persistence.Auth;

/// <summary>上次登录账号与免密令牌的本机 JSON 缓存。</summary>
public sealed class JsonLoginCache : ILoginCache
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _filePath;

    public JsonLoginCache(string? filePath = null)
    {
        var target = string.IsNullOrWhiteSpace(filePath) ? DefaultFilePath : filePath;
        _filePath = Path.GetFullPath(target);
    }

    public static string DefaultFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Spiritual Pivot", "login.json");

    public string FilePath => _filePath;

    public LoginCacheEntry Load()
    {
        if (!File.Exists(_filePath)) return default;
        var dto = JsonSerializer.Deserialize<CacheDto>(File.ReadAllText(_filePath), SerializerOptions);
        return dto is null
            ? default
            : new LoginCacheEntry(dto.LastUsername, dto.RememberPassword, dto.RememberToken);
    }

    public void Save(LoginCacheEntry entry)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        var tempFile = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var dto = new CacheDto(
                string.IsNullOrWhiteSpace(entry.LastUsername) ? null : entry.LastUsername.Trim(),
                entry.RememberPassword,
                entry.RememberPassword && !string.IsNullOrWhiteSpace(entry.RememberToken)
                    ? entry.RememberToken.Trim()
                    : null);
            File.WriteAllText(tempFile, JsonSerializer.Serialize(dto, SerializerOptions));
            File.Move(tempFile, _filePath, overwrite: true);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    private sealed record CacheDto(string? LastUsername, bool RememberPassword, string? RememberToken);
}
