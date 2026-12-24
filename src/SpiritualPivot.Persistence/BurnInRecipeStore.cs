using System.Diagnostics;
using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Kernel.Recipes;

namespace SpiritualPivot.Persistence;

/// <summary>基于 .burnin JSON 文件的配方存储与目录管理。</summary>
public sealed class BurnInRecipeStore : IBurnInRecipeStore
{
    public const int MaxFileBytes = 4 * 1024 * 1024;
    private const int SharingViolation = 32;
    private const int LockViolation = 33;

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

        var fileName = Path.GetFileName(fullPath);
        using var stream = OpenSharedRead(fullPath, fileName);
        var bytes = ReadBoundedBytes(stream, fileName);
        var updatedUtc = File.GetLastWriteTimeUtc(fullPath);
        var recipe = BurnInRecipeFormat.Parse(bytes, fileName);
        return new RecipeDocument(fullPath, recipe, new DateTimeOffset(updatedUtc, TimeSpan.Zero));
    }

    private static byte[] ReadBoundedBytes(FileStream stream, string fileName)
    {
        if (stream.Length == 0) throw new InvalidDataException($"配方文件内容为空：{fileName}。");
        if (stream.Length > MaxFileBytes)
            throw new InvalidDataException($"配方文件超过 {MaxFileBytes / (1024 * 1024)} MB 上限：{fileName}。");

        using var buffer = new MemoryStream((int)stream.Length);
        Span<byte> chunk = stackalloc byte[8192];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (buffer.Length + read > MaxFileBytes)
                throw new InvalidDataException($"配方文件超过 {MaxFileBytes / (1024 * 1024)} MB 上限：{fileName}。");
            buffer.Write(chunk[..read]);
        }

        if (buffer.Length == 0) throw new InvalidDataException($"配方文件内容为空：{fileName}。");
        return buffer.ToArray();
    }

    public RecipeDocument Create(string directory, string fileName, BurnInRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var targetPath = BuildTargetPath(directory, fileName);
        return WriteAtomically(targetPath, recipe, overwrite: false);
    }

    public RecipeDocument Save(string filePath, BurnInRecipe recipe, bool overwrite = true)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var targetPath = ValidateRecipeFilePath(filePath);
        return WriteAtomically(targetPath, recipe, overwrite);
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
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is SharingViolation or LockViolation)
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

    private static RecipeDocument WriteAtomically(string targetPath, BurnInRecipe recipe, bool overwrite)
    {
        var fileName = Path.GetFileName(targetPath);
        if (!overwrite && File.Exists(targetPath))
            throw new IOException($"同名配方文件“{fileName}”已存在。");

        var directory = Path.GetDirectoryName(targetPath)
            ?? throw new ArgumentException($"无效的配方文件路径：{targetPath}。", nameof(targetPath));
        Directory.CreateDirectory(directory);

        var bytes = BurnInRecipeFormat.Serialize(recipe);
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write,
                       FileShare.None, bufferSize: 4096, FileOptions.SequentialScan))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            MoveIntoPlace(tempPath, targetPath, fileName, overwrite);
            var updatedUtc = File.GetLastWriteTimeUtc(targetPath);
            return new RecipeDocument(targetPath, recipe, new DateTimeOffset(updatedUtc, TimeSpan.Zero));
        }
        finally
        {
            CleanupTempFile(tempPath);
        }
    }

    private static void MoveIntoPlace(string tempPath, string targetPath, string fileName, bool overwrite)
    {
        try
        {
            File.Move(tempPath, targetPath, overwrite);
        }
        catch (IOException ex) when (!overwrite && File.Exists(targetPath))
        {
            throw new IOException($"同名配方文件“{fileName}”已存在。", ex);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is SharingViolation or LockViolation)
        {
            throw new IOException($"配方文件“{fileName}”正被其他程序占用，请关闭后重试。", ex);
        }
    }

    private static FileStream OpenSharedRead(string fullPath, string fileName)
    {
        try
        {
            return new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is SharingViolation or LockViolation)
        {
            throw new IOException($"配方文件“{fileName}”正被其他程序占用，请关闭后重试。", ex);
        }
    }

    private static void CleanupTempFile(string tempPath)
    {
        if (!File.Exists(tempPath)) return;
        try
        {
            File.Delete(tempPath);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("[SpiritualPivot] 清理配方临时文件失败：{0}，原因：{1}", tempPath, ex.Message);
        }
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
