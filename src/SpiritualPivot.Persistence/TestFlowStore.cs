using System.Diagnostics;
using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Persistence;

/// <summary>基于 .flow JSON 文件的测试流程存储与目录管理。</summary>
public sealed class TestFlowStore : ITestFlowStore
{
    public const int MaxFileBytes = 4 * 1024 * 1024;
    private const string Label = "流程";
    private const string FileLabel = "流程文件";

    public FlowCatalog List(string directory)
    {
        FileNames.ValidateDirectory(directory, Label);
        var fullDirectory = Path.GetFullPath(directory);
        if (!Directory.Exists(fullDirectory)) return new FlowCatalog([], []);

        var files = Directory.EnumerateFiles(fullDirectory, $"*{ITestFlowStore.Extension}", SearchOption.TopDirectoryOnly)
            .Where(static path => FileNames.HasExtension(path, ITestFlowStore.Extension)
                && !string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)))
            .OrderBy(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);

        var items = new List<FlowDocument>();
        var failures = new List<FlowFailure>();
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
                Trace.TraceWarning("[SpiritualPivot] 流程文件未能加载：{0}，{1}", path, ex.Message);
                failures.Add(new FlowFailure(path, ex.Message));
            }
        }

        return new FlowCatalog(items, failures);
    }

    public FlowDocument Load(string filePath)
    {
        var fullPath = FileNames.ValidateFilePath(filePath, ITestFlowStore.Extension, Label);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"未找到流程文件：{fullPath}。", fullPath);

        var bytes = SafeFile.Read(fullPath, FileLabel, MaxFileBytes);
        var updatedUtc = File.GetLastWriteTimeUtc(fullPath);
        var flow = TestFlowFormat.Parse(bytes, Path.GetFileName(fullPath));
        return new FlowDocument(fullPath, flow, new DateTimeOffset(updatedUtc, TimeSpan.Zero));
    }

    public FlowDocument Create(string directory, string fileName, TestFlow flow)
    {
        ArgumentNullException.ThrowIfNull(flow);
        var targetPath = BuildTargetPath(directory, fileName);
        return Write(targetPath, flow, overwrite: false);
    }

    public FlowDocument Save(string filePath, TestFlow flow, bool overwrite = true)
    {
        ArgumentNullException.ThrowIfNull(flow);
        var targetPath = FileNames.ValidateFilePath(filePath, ITestFlowStore.Extension, Label);
        return Write(targetPath, flow, overwrite);
    }

    public void Delete(string filePath)
    {
        var fullPath = FileNames.ValidateFilePath(filePath, ITestFlowStore.Extension, Label);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"流程文件不存在：{fullPath}。", fullPath);

        try
        {
            File.Delete(fullPath);
        }
        catch (IOException ex) when (SafeFile.IsInUse(ex))
        {
            throw new IOException($"流程文件“{Path.GetFileName(fullPath)}”正被其他程序占用，请关闭后重试。", ex);
        }
    }

    /// <summary>校验文件名并返回完整的 .flow 目标路径。</summary>
    public static string BuildTargetPath(string directory, string fileName) =>
        FileNames.BuildTargetPath(directory, fileName, ITestFlowStore.Extension, Label);

    private static FlowDocument Write(string targetPath, TestFlow flow, bool overwrite)
    {
        var bytes = TestFlowFormat.Serialize(flow);
        if (bytes.Length > MaxFileBytes) throw new IOException($"流程内容超过 {MaxFileBytes / (1024 * 1024)} MB，没有保存。");
        SafeFile.Write(targetPath, bytes, overwrite, FileLabel);
        return new FlowDocument(targetPath, flow, new DateTimeOffset(File.GetLastWriteTimeUtc(targetPath), TimeSpan.Zero));
    }
}
