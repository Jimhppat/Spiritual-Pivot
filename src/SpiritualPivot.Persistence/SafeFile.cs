using System.Diagnostics;

namespace SpiritualPivot.Persistence;

/// <summary>配方目录中文件的共享读取和原子写入。</summary>
internal static class SafeFile
{
    private const int SharingViolation = 32;
    private const int LockViolation = 33;

    /// <summary>文件正被其他程序占用。</summary>
    public static bool IsInUse(IOException ex) => (ex.HResult & 0xFFFF) is SharingViolation or LockViolation;

    /// <summary>读取全部内容，别的程序打开着也能读。</summary>
    /// <param name="label">出错时怎么称呼这个文件，如“配方文件”。</param>
    public static byte[] Read(string fullPath, string label, int maxBytes)
    {
        var fileName = Path.GetFileName(fullPath);
        using var stream = OpenShared(fullPath, label, fileName);
        if (stream.Length == 0) throw new InvalidDataException($"{label}内容为空：{fileName}。");
        if (stream.Length > maxBytes) throw TooLarge();

        using var buffer = new MemoryStream((int)stream.Length);
        Span<byte> chunk = stackalloc byte[8192];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            // 读取途中文件还可能变长。
            if (buffer.Length + read > maxBytes) throw TooLarge();
            buffer.Write(chunk[..read]);
        }

        if (buffer.Length == 0) throw new InvalidDataException($"{label}内容为空：{fileName}。");
        return buffer.ToArray();

        InvalidDataException TooLarge() => new($"{label}超过 {maxBytes / (1024 * 1024)} MB 上限：{fileName}。");
    }

    /// <summary>先写临时文件再替换，中途失败不破坏原文件。</summary>
    /// <param name="overwrite">为 false 时，已有同名文件就拒绝。</param>
    public static void Write(string targetPath, byte[] bytes, bool overwrite, string label) =>
        WriteStream(targetPath, stream => stream.Write(bytes), overwrite, label);

    /// <summary>流式写入临时文件后原子替换，避免整块内存缓冲。</summary>
    public static void WriteStream(string targetPath, Action<FileStream> write, bool overwrite, string label)
    {
        var fileName = Path.GetFileName(targetPath);
        if (!overwrite && File.Exists(targetPath)) throw new IOException($"同名{label}“{fileName}”已存在。");

        var directory = Path.GetDirectoryName(targetPath)
            ?? throw new ArgumentException($"无效的文件路径：{targetPath}。", nameof(targetPath));
        Directory.CreateDirectory(directory);

        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write,
                       FileShare.None, bufferSize: 16384, FileOptions.SequentialScan))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            Move(tempPath, targetPath, fileName, overwrite, label);
        }
        finally
        {
            Cleanup(tempPath);
        }
    }

    private static void Move(string tempPath, string targetPath, string fileName, bool overwrite, string label)
    {
        try
        {
            File.Move(tempPath, targetPath, overwrite);
        }
        catch (IOException ex) when (!overwrite && File.Exists(targetPath))
        {
            throw new IOException($"同名{label}“{fileName}”已存在。", ex);
        }
        catch (IOException ex) when (IsInUse(ex))
        {
            throw new IOException($"{label}“{fileName}”正被其他程序占用，请关闭后重试。", ex);
        }
        catch (UnauthorizedAccessException ex) when (overwrite && File.Exists(targetPath) && IsTargetLocked(targetPath))
        {
            throw new IOException($"{label}“{fileName}”正被其他程序占用，请关闭后重试。", ex);
        }
    }

    private static bool IsTargetLocked(string targetPath)
    {
        try
        {
            using var _ = new FileStream(targetPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException ex) when (IsInUse(ex)) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static FileStream OpenShared(string fullPath, string label, string fileName)
    {
        try
        {
            return new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (IOException ex) when (IsInUse(ex))
        {
            throw new IOException($"{label}“{fileName}”正被其他程序占用，请关闭后重试。", ex);
        }
    }

    private static void Cleanup(string tempPath)
    {
        if (!File.Exists(tempPath)) return;
        try
        {
            File.Delete(tempPath);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("[SpiritualPivot] 清理临时文件失败：{0}，原因：{1}", tempPath, ex.Message);
        }
    }
}
