using System.Diagnostics;
using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Kernel.Recipes;

namespace SpiritualPivot.Persistence;

/// <summary>基于 .burnin JSON 文件的配方存储与目录管理。</summary>
public sealed class BurnInRecipeStore : IBurnInRecipeStore
{
    public const int MaxFileBytes = 4 * 1024 * 1024;
    private const string Label = "配方文件";

    private static readonly HashSet<string> ReservedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public RecipeCatalog List(string directory)
    {
        ValidateDirectoryPath(directory);
        var fullDirectory = Path.GetFullPath(directory);
        if (!Directory.Exists(fullDirectory)) return new RecipeCatalog([], []);

        var files = Directory.EnumerateFiles(fullDirectory, $"*{IBurnInRecipeStore.Extension}", SearchOption.TopDirectoryOnly)
            .Where(static path => HasBurnInExtension(path) && !string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)))
            .OrderBy(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);

        var items = new List<RecipeDocument>();
        var failures = new List<RecipeFailure>();
        foreach (var path in files)
        {
            try
            {
                items.Add(Load(path));
            }
            catch (FileNotFoundException)
            {
                // 扫描期间被外部删除的文件直接跳过。
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("[SpiritualPivot] 配方文件未能加载：{0}，{1}", path, ex.Message);
                failures.Add(new RecipeFailure(path, ex.Message));
            }
        }

        return new RecipeCatalog(items, failures);
    }

    public RecipeDocument Load(string filePath)
    {
        var fullPath = ValidateRecipeFilePath(filePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"未找到配方文件：{fullPath}。", fullPath);

        var bytes = SafeFile.Read(fullPath, Label, MaxFileBytes);
        var updatedUtc = File.GetLastWriteTimeUtc(fullPath);
        var recipe = BurnInRecipeFormat.Parse(bytes, Path.GetFileName(fullPath));
        return new RecipeDocument(fullPath, recipe, new DateTimeOffset(updatedUtc, TimeSpan.Zero));
    }

    public RecipeDocument Create(string directory, string fileName, BurnInRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var targetPath = BuildTargetPath(directory, fileName);
        return Write(targetPath, recipe, overwrite: false);
    }

    public RecipeDocument Save(string filePath, BurnInRecipe recipe, bool overwrite = true)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var targetPath = ValidateRecipeFilePath(filePath);
        return Write(targetPath, recipe, overwrite);
    }

    public void Delete(string filePath)
    {
        var fullPath = ValidateRecipeFilePath(filePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"配方文件不存在：{fullPath}。", fullPath);

        try
        {
            File.Delete(fullPath);
        }
        catch (IOException ex) when (SafeFile.IsInUse(ex))
        {
            throw new IOException($"配方文件“{Path.GetFileName(fullPath)}”正被其他程序占用，请关闭后重试。", ex);
        }
    }

    /// <summary>校验文件名并返回完整的 .burnin 目标路径。</summary>
    public static string BuildTargetPath(string directory, string fileName)
    {
        ValidateDirectoryPath(directory);
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("文件名不能为空或纯空白。", nameof(fileName));

        var raw = fileName.Trim();
        var stem = raw.EndsWith(IBurnInRecipeStore.Extension, StringComparison.OrdinalIgnoreCase)
            ? raw[..^IBurnInRecipeStore.Extension.Length]
            : raw;

        ValidateFileNameSegment(stem);
        return Path.Combine(Path.GetFullPath(directory), $"{stem}{IBurnInRecipeStore.Extension}");
    }

    private static RecipeDocument Write(string targetPath, BurnInRecipe recipe, bool overwrite)
    {
        var bytes = BurnInRecipeFormat.Serialize(recipe);
        if (bytes.Length > MaxFileBytes) throw new IOException($"配方内容超过 {MaxFileBytes / (1024 * 1024)} MB，没有保存。");
        SafeFile.Write(targetPath, bytes, overwrite, Label);
        return new RecipeDocument(targetPath, recipe, new DateTimeOffset(File.GetLastWriteTimeUtc(targetPath), TimeSpan.Zero));
    }

    private static void ValidateDirectoryPath(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("配方目录不能为空或纯空白。", nameof(directory));
    }

    private static string ValidateRecipeFilePath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("配方文件路径不能为空或纯空白。", nameof(filePath));

        var fullPath = Path.GetFullPath(filePath);
        if (!HasBurnInExtension(fullPath) || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(fullPath)))
            throw new ArgumentException($"配方文件后缀必须为 {IBurnInRecipeStore.Extension}。", nameof(filePath));

        return fullPath;
    }

    private static bool HasBurnInExtension(string path) =>
        Path.GetExtension(path).Equals(IBurnInRecipeStore.Extension, StringComparison.OrdinalIgnoreCase);

    private static void ValidateFileNameSegment(string stem)
    {
        if (string.IsNullOrWhiteSpace(stem) || stem is "." or ".." || stem.EndsWith('.') || stem.EndsWith(' '))
            throw new ArgumentException($"文件名“{stem}”不是合法的配方文件名。", nameof(stem));

        if (stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            stem.Contains('/') || stem.Contains('\\') || stem.Contains(':'))
            throw new ArgumentException($"文件名“{stem}”包含非法字符。", nameof(stem));

        foreach (var ch in stem)
        {
            if (char.IsControl(ch))
                throw new ArgumentException($"文件名“{stem}”包含控制字符。", nameof(stem));
        }

        var dotIndex = stem.IndexOf('.');
        var baseName = dotIndex >= 0 ? stem[..dotIndex] : stem;
        if (ReservedFileNames.Contains(baseName))
            throw new ArgumentException($"文件名“{stem}”为系统保留名称，禁止使用。", nameof(stem));
    }
}
