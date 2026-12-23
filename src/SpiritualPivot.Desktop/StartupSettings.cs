using System.Text.Json;

namespace SpiritualPivot.Desktop;

internal sealed class StartupSettings(string filePath)
{
    private sealed record Preferences(
        string? DefaultProjectPath,
        string? ProjectDirectory = null,
        string? DriverDirectory = null,
        string? RecipeDirectory = null);

    public static string DefaultProjectDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify),
        "Spiritual Pivot", "Projects");

    public static string DefaultDriverDirectory { get; } = Path.Combine(AppContext.BaseDirectory, "drivers");

    public static string DefaultRecipeDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify),
        "Spiritual Pivot", "Recipes");

    public string ProjectDirectory { get; private set; } = DefaultProjectDirectory;
    public string DriverDirectory { get; private set; } = DefaultDriverDirectory;
    public string RecipeDirectory { get; private set; } = DefaultRecipeDirectory;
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
            throw new InvalidDataException("项目设置文件格式错误。请在“设置”中重新设置项目路径并保存。", ex);
        }
        if (settings is null) throw new InvalidDataException("项目设置内容为空。");
        // 早期配置仅保存启动项目。目录可暂时离线，不在启动时访问它。
        var directory = settings.ProjectDirectory ?? DefaultProjectDirectory;
        if (!Path.IsPathFullyQualified(directory))
            throw new InvalidDataException("项目存储路径必须使用完整路径。");
        ProjectDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var drivers = settings.DriverDirectory ?? DefaultDriverDirectory;
        if (!Path.IsPathFullyQualified(drivers)) throw new InvalidDataException("驱动目录必须使用完整路径。");
        DriverDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(drivers));
        var recipes = settings.RecipeDirectory ?? DefaultRecipeDirectory;
        if (!Path.IsPathFullyQualified(recipes)) throw new InvalidDataException("配方目录必须使用完整路径。");
        RecipeDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(recipes));
        if (settings.DefaultProjectPath is { } path && !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("默认打开项目必须使用完整路径。");
        DefaultProjectPath = settings.DefaultProjectPath;
    }

    public void Save(string projectDirectory, string? projectPath, string driverDirectory, string? recipeDirectory = null)
    {
        var resolvedRecipes = recipeDirectory ?? RecipeDirectory;
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var temporaryFile = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var preferences = new Preferences(
                projectPath,
                projectDirectory,
                driverDirectory == DefaultDriverDirectory ? null : driverDirectory,
                resolvedRecipes == DefaultRecipeDirectory ? null : resolvedRecipes);
            File.WriteAllText(temporaryFile, JsonSerializer.Serialize(preferences));
            File.Move(temporaryFile, filePath, overwrite: true);
            ProjectDirectory = projectDirectory;
            DefaultProjectPath = projectPath;
            DriverDirectory = driverDirectory;
            RecipeDirectory = resolvedRecipes;
        }
        finally
        {
            File.Delete(temporaryFile);
        }
    }
}
