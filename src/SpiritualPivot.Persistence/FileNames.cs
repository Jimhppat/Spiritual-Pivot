namespace SpiritualPivot.Persistence;

/// <summary>配方与测试流程共用的目录、文件名与后缀校验。</summary>
internal static class FileNames
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static void ValidateDirectory(string directory, string label)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException($"{label}目录不能为空或纯空白。", nameof(directory));
    }

    public static string ValidateFilePath(string filePath, string extension, string label)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException($"{label}文件路径不能为空或纯空白。", nameof(filePath));

        var fullPath = Path.GetFullPath(filePath);
        if (!HasExtension(fullPath, extension) || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(fullPath)))
            throw new ArgumentException($"{label}文件后缀必须为 {extension}。", nameof(filePath));

        return fullPath;
    }

    public static string BuildTargetPath(string directory, string fileName, string extension, string label)
    {
        ValidateDirectory(directory, label);
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("文件名不能为空或纯空白。", nameof(fileName));

        var raw = fileName.Trim();
        var stem = raw.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            ? raw[..^extension.Length]
            : raw;

        ValidateStem(stem, label);
        return Path.Combine(Path.GetFullPath(directory), $"{stem}{extension}");
    }

    public static bool HasExtension(string path, string extension) =>
        Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase);

    private static void ValidateStem(string stem, string label)
    {
        if (string.IsNullOrWhiteSpace(stem) || stem is "." or ".." || stem.EndsWith('.') || stem.EndsWith(' '))
            throw new ArgumentException($"文件名“{stem}”不是合法的{label}文件名。", nameof(stem));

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
        if (Reserved.Contains(baseName))
            throw new ArgumentException($"文件名“{stem}”为系统保留名称，禁止使用。", nameof(stem));
    }
}
