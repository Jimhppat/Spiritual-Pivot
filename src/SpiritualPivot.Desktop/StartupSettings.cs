using System.Diagnostics;
using System.Text.Json;
using SpiritualPivot.Kernel.Products;

namespace SpiritualPivot.Desktop;

internal sealed class StartupSettings(string filePath)
{
    private sealed record Preferences(
        string? DefaultProjectPath,
        string? ProjectDirectory = null,
        string? DriverDirectory = null,
        string? RecipeDirectory = null,
        int? ContinuousFailSeconds = null,
        int? ContinuousFailCount = null);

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

    /// <summary>不良防抖参数，开始测试时取用。</summary>
    public FailDebouncePolicy DebouncePolicy { get; private set; } = FailDebouncePolicy.Default;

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
            throw new InvalidDataException("项目设置文件格式错误。请在“设置”中检查各项设置并重新保存。", ex);
        }
        if (settings is null) throw new InvalidDataException("项目设置内容为空。");
        // 早期配置仅保存启动项目。目录可暂时离线，不在启动时访问它。
        var directory = settings.ProjectDirectory ?? DefaultProjectDirectory;
        if (!Path.IsPathFullyQualified(directory))
            throw new InvalidDataException("项目存储路径必须使用完整路径。");
        var drivers = settings.DriverDirectory ?? DefaultDriverDirectory;
        if (!Path.IsPathFullyQualified(drivers)) throw new InvalidDataException("驱动目录必须使用完整路径。");
        var recipes = settings.RecipeDirectory ?? DefaultRecipeDirectory;
        if (!Path.IsPathFullyQualified(recipes)) throw new InvalidDataException("配方目录必须使用完整路径。");
        if (settings.DefaultProjectPath is { } path && !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("默认打开项目必须使用完整路径。");
        var debounce = ReadDebounce(settings);

        // 全部校验通过才生效，避免只改了一半。
        ProjectDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        DriverDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(drivers));
        RecipeDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(recipes));
        DefaultProjectPath = settings.DefaultProjectPath;
        DebouncePolicy = debounce;
    }

    private static FailDebouncePolicy ReadDebounce(Preferences settings)
    {
        var fallback = FailDebouncePolicy.Default;
        try
        {
            return new(
                settings.ContinuousFailSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : fallback.ContinuousFailDuration,
                settings.ContinuousFailCount ?? fallback.ContinuousFailCount);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new InvalidDataException(
                $"不良防抖设置超出范围。连续不良时间应为 {FailDebouncePolicy.MinSeconds} 到 {FailDebouncePolicy.MaxSeconds} 秒，" +
                $"连续不良次数应为 {FailDebouncePolicy.MinCount} 到 {FailDebouncePolicy.MaxCount} 次。", ex);
        }
    }

    internal static bool SamePath(string? left, string? right)
    {
        if (left is null || right is null) return left is null && right is null;
        var a = Path.IsPathFullyQualified(left) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)) : left.Trim();
        var b = Path.IsPathFullyQualified(right) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)) : right.Trim();
        return string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    public void Save(string projectDirectory, string? projectPath, string driverDirectory, string? recipeDirectory = null,
        FailDebouncePolicy? debouncePolicy = null)
    {
        var debounce = debouncePolicy ?? DebouncePolicy;
        var normalizedProjects = NormalizePath(projectDirectory);
        var normalizedDrivers = NormalizePath(driverDirectory);
        var normalizedRecipes = NormalizePath(recipeDirectory ?? RecipeDirectory);
        var normalizedPath = projectPath is null ? null : NormalizePath(projectPath);

        if (Path.GetDirectoryName(filePath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        var temporaryFile = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var preferences = new Preferences(
                normalizedPath,
                normalizedProjects,
                SamePath(normalizedDrivers, DefaultDriverDirectory) ? null : normalizedDrivers,
                SamePath(normalizedRecipes, DefaultRecipeDirectory) ? null : normalizedRecipes,
                (int)debounce.ContinuousFailDuration.TotalSeconds,
                debounce.ContinuousFailCount);
            File.WriteAllText(temporaryFile, JsonSerializer.Serialize(preferences));
            File.Move(temporaryFile, filePath, overwrite: true);
            ProjectDirectory = normalizedProjects;
            DefaultProjectPath = normalizedPath;
            DriverDirectory = normalizedDrivers;
            RecipeDirectory = normalizedRecipes;
            DebouncePolicy = debounce;
        }
        finally
        {
            if (File.Exists(temporaryFile))
            {
                try { File.Delete(temporaryFile); }
                catch (Exception ex) { Trace.TraceWarning("[SpiritualPivot] 清理临时设置文件失败：{0}", ex.Message); }
            }
        }
    }

    private static string NormalizePath(string path) =>
        Path.IsPathFullyQualified(path) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) : path;
}
