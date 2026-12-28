using System.Diagnostics;
using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Kernel.Recipes;

namespace SpiritualPivot.Persistence;

/// <summary>基于 .burnin JSON 文件的配方存储与目录管理。</summary>
public sealed class BurnInRecipeStore : IBurnInRecipeStore
{
    public const int MaxFileBytes = 4 * 1024 * 1024;
    private const string Label = "配方";
    private const string FileLabel = "配方文件";

    public RecipeCatalog List(string directory)
    {
        FileNames.ValidateDirectory(directory, Label);
        var fullDirectory = Path.GetFullPath(directory);
        if (!Directory.Exists(fullDirectory)) return new RecipeCatalog([], []);

        var files = Directory.EnumerateFiles(fullDirectory, $"*{IBurnInRecipeStore.Extension}", SearchOption.TopDirectoryOnly)
            .Where(static path => FileNames.HasExtension(path, IBurnInRecipeStore.Extension)
                && !string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)))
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
        var fullPath = FileNames.ValidateFilePath(filePath, IBurnInRecipeStore.Extension, Label);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"未找到配方文件：{fullPath}。", fullPath);

        var bytes = SafeFile.Read(fullPath, FileLabel, MaxFileBytes);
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
        var targetPath = FileNames.ValidateFilePath(filePath, IBurnInRecipeStore.Extension, Label);
        return Write(targetPath, recipe, overwrite);
    }

    public void Delete(string filePath)
    {
        var fullPath = FileNames.ValidateFilePath(filePath, IBurnInRecipeStore.Extension, Label);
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
    public static string BuildTargetPath(string directory, string fileName) =>
        FileNames.BuildTargetPath(directory, fileName, IBurnInRecipeStore.Extension, Label);

    private static RecipeDocument Write(string targetPath, BurnInRecipe recipe, bool overwrite)
    {
        var bytes = BurnInRecipeFormat.Serialize(recipe);
        if (bytes.Length > MaxFileBytes) throw new IOException($"配方内容超过 {MaxFileBytes / (1024 * 1024)} MB，没有保存。");
        SafeFile.Write(targetPath, bytes, overwrite, FileLabel);
        return new RecipeDocument(targetPath, recipe, new DateTimeOffset(File.GetLastWriteTimeUtc(targetPath), TimeSpan.Zero));
    }
}
