using System.ComponentModel;
using System.Globalization;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

internal sealed class SettingsViewModel(StartupSettings settings, string? currentProjectPath) : INotifyPropertyChanged
{
    public string? CurrentProjectPath => currentProjectPath;
    public bool CanResetDirectory => !StartupSettings.SamePath(ProjectDirectory, StartupSettings.DefaultProjectDirectory);
    public bool HasSelection => SelectedPath is not null;
    public bool CanUseCurrent => currentProjectPath is not null && !StartupSettings.SamePath(currentProjectPath, SelectedPath);

    public string ProjectDirectory
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(ProjectDirectory)));
            PropertyChanged?.Invoke(this, new(nameof(CanResetDirectory)));
        }
    } = settings.ProjectDirectory;

    public bool CanResetDrivers => !StartupSettings.SamePath(DriverDirectory, StartupSettings.DefaultDriverDirectory);

    public string DriverDirectory
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(DriverDirectory)));
            PropertyChanged?.Invoke(this, new(nameof(CanResetDrivers)));
        }
    } = settings.DriverDirectory;

    public bool CanResetRecipes => !StartupSettings.SamePath(RecipeDirectory, StartupSettings.DefaultRecipeDirectory);

    public string RecipeDirectory
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(RecipeDirectory)));
            PropertyChanged?.Invoke(this, new(nameof(CanResetRecipes)));
        }
    } = settings.RecipeDirectory;

    public string? SelectedPath
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(SelectedPath)));
            PropertyChanged?.Invoke(this, new(nameof(HasSelection)));
            PropertyChanged?.Invoke(this, new(nameof(CanUseCurrent)));
        }
    } = settings.DefaultProjectPath;

    public int MinimumFailSeconds => FailDebouncePolicy.MinSeconds;
    public int MaximumFailSeconds => FailDebouncePolicy.MaxSeconds;
    public int MinimumFailCount => FailDebouncePolicy.MinCount;
    public int MaximumFailCount => FailDebouncePolicy.MaxCount;
    public int CurrentFailSeconds => SecondsOf(settings.DebouncePolicy);
    public int CurrentFailCount => settings.DebouncePolicy.ContinuousFailCount;
    public bool CanResetDebounce => FailSecondsText != $"{SecondsOf(FailDebouncePolicy.Default)}" ||
        FailCountText != $"{FailDebouncePolicy.Default.ContinuousFailCount}";

    public string? FailSecondsText
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(FailSecondsText)));
            PropertyChanged?.Invoke(this, new(nameof(CanResetDebounce)));
        }
    } = $"{SecondsOf(settings.DebouncePolicy)}";

    public string? FailCountText
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(FailCountText)));
            PropertyChanged?.Invoke(this, new(nameof(CanResetDebounce)));
        }
    } = $"{settings.DebouncePolicy.ContinuousFailCount}";

    public void ResetDebounce() => (FailSecondsText, FailCountText) =
        ($"{SecondsOf(FailDebouncePolicy.Default)}", $"{FailDebouncePolicy.Default.ContinuousFailCount}");

    public Task<(string Title, string Message)?> SaveAsync()
    {
        var directory = ProjectDirectory;
        var path = SelectedPath;
        var drivers = DriverDirectory;
        var recipes = RecipeDirectory;
        var (failSeconds, failCount) = (FailSecondsText, FailCountText);
        return Task.Run<(string Title, string Message)?>(() =>
        {
            // 只校验本次修改的选项，避免离线目录和失效的启动项目互相阻塞。
            if (!StartupSettings.SamePath(directory, settings.ProjectDirectory) &&
                ValidateDirectory(directory, StartupSettings.DefaultProjectDirectory) is { } directoryError)
                return ("无法设置项目存储路径", directoryError);

            if (path is not null && !StartupSettings.SamePath(path, settings.DefaultProjectPath))
            {
                if (!Path.IsPathFullyQualified(path))
                    return ("无法设置默认打开项目", "默认打开项目必须使用完整路径。");
                if (!TopologyProject.TryOpen(path, out _, out var error))
                    return ($"无法设置默认打开项目 · {Path.GetFileName(path)}", error);
            }

            if (!StartupSettings.SamePath(drivers, settings.DriverDirectory))
            {
                if (!Path.IsPathFullyQualified(drivers))
                    return ("无法设置驱动目录", "请选择本地文件夹的完整路径。");
                if (!StartupSettings.SamePath(drivers, StartupSettings.DefaultDriverDirectory) && !Directory.Exists(drivers))
                    return ("无法设置驱动目录", "文件夹不存在或无法访问，请重新选择。");
            }

            if (!StartupSettings.SamePath(recipes, settings.RecipeDirectory) &&
                ValidateDirectory(recipes, StartupSettings.DefaultRecipeDirectory) is { } recipeError)
                return ("无法设置配方目录", recipeError);

            if (!TryParse(failSeconds, FailDebouncePolicy.MinSeconds, FailDebouncePolicy.MaxSeconds, out var seconds))
                return ("无法设置连续不良时间", $"请输入 {FailDebouncePolicy.MinSeconds} 到 {FailDebouncePolicy.MaxSeconds} 的整数。");
            if (!TryParse(failCount, FailDebouncePolicy.MinCount, FailDebouncePolicy.MaxCount, out var count))
                return ("无法设置连续不良次数", $"请输入 {FailDebouncePolicy.MinCount} 到 {FailDebouncePolicy.MaxCount} 的整数。");

            settings.Save(directory, path, drivers, recipes, new(TimeSpan.FromSeconds(seconds), count));
            return null;
        });
    }

    private static int SecondsOf(FailDebouncePolicy policy) => (int)policy.ContinuousFailDuration.TotalSeconds;

    private static bool TryParse(string? text, int min, int max, out int value) =>
        int.TryParse(text, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out value) &&
        value >= min && value <= max;

    private static string? ValidateDirectory(string directory, string defaultDirectory)
    {
        if (!Path.IsPathFullyQualified(directory)) return "请选择本地文件夹的完整路径。";
        if (!Directory.Exists(directory))
        {
            // 默认目录由首次新建时创建。
            if (StartupSettings.SamePath(directory, defaultDirectory) && !File.Exists(directory)) return null;
            return "文件夹不存在或无法访问，请重新选择。";
        }

        try
        {
            // 只尝试创建全新的临时文件，关闭时由系统清理。
            using var probe = File.OpenHandle(Path.Combine(directory, Path.GetRandomFileName()),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, FileOptions.DeleteOnClose);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "无法写入该文件夹，请检查目录权限或选择其他位置。";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
