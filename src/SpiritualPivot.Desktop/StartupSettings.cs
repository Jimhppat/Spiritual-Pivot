using System.Text.Json;

namespace SpiritualPivot.Desktop;

internal sealed class StartupSettings(string filePath)
{
    private sealed record Preferences(string? DefaultProjectPath);

    public string? DefaultProjectPath { get; private set; }

    public static StartupSettings ForCurrentUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Spiritual Pivot", "settings.json"));

    public void Load()
    {
        if (!File.Exists(filePath)) return;

        Preferences? settings;
        try
        {
            settings = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(filePath));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("启动设置文件格式错误。请在“设置”中重新选择默认启动项目并保存。", ex);
        }
        if (settings is null) throw new InvalidDataException("启动设置内容为空。");
        if (settings.DefaultProjectPath is { } path && !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("默认启动项目必须使用完整路径。");
        DefaultProjectPath = settings.DefaultProjectPath;
    }

    public void Save(string? projectPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var temporaryFile = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryFile, JsonSerializer.Serialize(new Preferences(projectPath)));
            File.Move(temporaryFile, filePath, overwrite: true);
            DefaultProjectPath = projectPath;
        }
        finally
        {
            File.Delete(temporaryFile);
        }
    }
}
