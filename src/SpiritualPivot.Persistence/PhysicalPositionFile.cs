using System.Buffers;
using System.Diagnostics;
using System.Text.Json;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>物理编号 JSON 读写、原子替换与回滚。</summary>
internal static class PhysicalPositionFile
{
    private const string ProjectIdPropertyName = "projectId";
    private const string PositionsPropertyName = "positions";
    private const string CompanionExtension = ".positions.json";

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true };
    private static readonly JsonDocumentOptions ReaderOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow
    };

    public static string GetCompanionPath(string databaseFilePath)
    {
        if (string.IsNullOrWhiteSpace(databaseFilePath))
            throw new ArgumentException("数据库文件路径不能为空或纯空白。", nameof(databaseFilePath));

        var fullPath = Path.GetFullPath(databaseFilePath);
        var directory = Path.GetDirectoryName(fullPath);
        var fileStem = Path.GetFileNameWithoutExtension(fullPath);
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(fileStem))
            throw new ArgumentException($"无效的项目数据库文件路径：{databaseFilePath}。", nameof(databaseFilePath));

        return Path.Combine(directory, $"{fileStem}{CompanionExtension}");
    }

    public static (string TempPath, byte[] WrittenBytes) WriteToTempFile(
        string targetJsonPath, Guid projectId, IReadOnlyDictionary<Guid, int> positions)
    {
        var writtenBytes = SerializePositions(projectId, positions);
        var tempPath = $"{targetJsonPath}.{Guid.NewGuid():N}.tmp";
        WriteTempBytes(tempPath, writtenBytes);
        return (tempPath, writtenBytes);
    }

    public static (Guid ProjectId, Dictionary<Guid, int> Positions) ReadAndValidate(string jsonFilePath)
    {
        var (projectId, positions, _) = ReadAndValidateWithBytes(jsonFilePath);
        return (projectId, positions);
    }

    public static (Guid ProjectId, Dictionary<Guid, int> Positions, byte[] RawBytes) ReadAndValidateWithBytes(
        string jsonFilePath)
    {
        if (!File.Exists(jsonFilePath))
            throw new FileNotFoundException($"物理编号 JSON 文件缺失：{jsonFilePath}。禁止静默重新分配物理编号。", jsonFilePath);

        var content = File.ReadAllBytes(jsonFilePath);
        if (content.Length == 0) throw new InvalidDataException($"物理编号 JSON 文件为空：{jsonFilePath}。");

        using var document = ParseJson(content, jsonFilePath);
        var (projectId, positionsElement) = ParseRootObject(document.RootElement);
        return (projectId, ParsePositions(positionsElement), content);
    }

    public static void ReplaceAtomically(string tempFilePath, string targetFilePath, string backupFilePath) =>
        File.Replace(tempFilePath, targetFilePath, backupFilePath, ignoreMetadataErrors: true);

    /// <summary>目标未被外部改动时安全恢复备份。</summary>
    public static void RestoreBackupIfTargetUnchanged(
        string backupFilePath, string targetFilePath, ReadOnlySpan<byte> expectedTargetBytes)
    {
        if (!File.Exists(backupFilePath))
            throw new FileNotFoundException($"无法恢复物理编号 JSON，备份文件不存在：{backupFilePath}。", backupFilePath);
        if (!File.Exists(targetFilePath))
            throw new InvalidDataException($"回滚恢复时目标 JSON 文件已不存在，已保留原始备份供人工恢复：{backupFilePath}。");

        if (!File.ReadAllBytes(targetFilePath).AsSpan().SequenceEqual(expectedTargetBytes))
            throw new InvalidDataException(
                $"回滚恢复时检测到目标 JSON 文件在替换后又发生外部修改，为避免覆盖较新外部修改已保留备份文件：{backupFilePath}。");

        var restoreVerifyPath = $"{targetFilePath}.{Guid.NewGuid():N}.restorechk";
        File.Replace(backupFilePath, targetFilePath, restoreVerifyPath, ignoreMetadataErrors: true);
        if (!File.ReadAllBytes(restoreVerifyPath).AsSpan().SequenceEqual(expectedTargetBytes))
            throw new InvalidDataException(
                $"回滚替换瞬间检测到目标 JSON 文件存在更新的外部修改，已将该外部版本保留在：{restoreVerifyPath}。");

        File.Delete(restoreVerifyPath);
    }

    /// <summary>提交后清理备份，失败仅记 Trace 警告。</summary>
    public static bool CleanupBackupAfterCommit(string backupFilePath)
    {
        if (!File.Exists(backupFilePath)) return true;
        try
        {
            File.Delete(backupFilePath);
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[SpiritualPivot] 事务已成功提交，但清理物理编号备份文件失败（已保留备份文件）：{backupFilePath}。原因：{ex}");
            return false;
        }
    }

    private static byte[] SerializePositions(Guid projectId, IReadOnlyDictionary<Guid, int> positions)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer, WriterOptions);
        writer.WriteStartObject();
        writer.WriteString(ProjectIdPropertyName, projectId.ToString("D"));
        writer.WriteStartObject(PositionsPropertyName);
        foreach (var pair in positions.OrderBy(static p => p.Key.ToString("D"), StringComparer.Ordinal))
            writer.WriteNumber(pair.Key.ToString("D"), pair.Value);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteTempBytes(string tempPath, byte[] writtenBytes)
    {
        try
        {
            using var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, bufferSize: 4096, FileOptions.SequentialScan);
            stream.Write(writtenBytes);
            stream.Flush(flushToDisk: true);
        }
        catch (Exception primaryEx)
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); }
                catch (Exception cleanupEx)
                {
                    throw new AggregateException($"写入临时 JSON 文件失败且清理临时文件 \"{tempPath}\" 也失败。", primaryEx, cleanupEx);
                }
            }

            throw;
        }
    }

    private static JsonDocument ParseJson(byte[] content, string jsonFilePath)
    {
        try { return JsonDocument.Parse(content, ReaderOptions); }
        catch (JsonException ex) { throw new InvalidDataException($"物理编号 JSON 文件损坏或语法非法：{jsonFilePath}。", ex); }
    }

    private static (Guid ProjectId, JsonElement Positions) ParseRootObject(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("物理编号 JSON 根节点必须为对象。");

        Guid? projectId = null;
        JsonElement? positionsElement = null;
        foreach (var property in root.EnumerateObject())
        {
            if (property.NameEquals(ProjectIdPropertyName))
                projectId = ReadProjectId(property.Value, projectId);
            else if (property.NameEquals(PositionsPropertyName))
                positionsElement = ReadPositionsElement(property.Value, positionsElement);
            else
                throw new InvalidDataException($"物理编号 JSON 包含未知字段：\"{property.Name}\"。");
        }

        if (projectId is null) throw new InvalidDataException("物理编号 JSON 缺少 projectId 字段。");
        if (positionsElement is null) throw new InvalidDataException("物理编号 JSON 缺少 positions 字段。");
        return (projectId.Value, positionsElement.Value);
    }

    private static Guid ReadProjectId(JsonElement value, Guid? existing)
    {
        if (existing is not null) throw new InvalidDataException($"物理编号 JSON 包含重复的 {ProjectIdPropertyName} 字段。");
        if (value.ValueKind != JsonValueKind.String ||
            !Guid.TryParseExact(value.GetString(), "D", out var parsed) ||
            !TopologyTree.IsValidNodeId(parsed))
            throw new InvalidDataException("物理编号 JSON 中的 projectId 不是合法的 RFC 9562 UUID v7。");
        return parsed;
    }

    private static JsonElement ReadPositionsElement(JsonElement value, JsonElement? existing)
    {
        if (existing is not null) throw new InvalidDataException($"物理编号 JSON 包含重复的 {PositionsPropertyName} 字段。");
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("物理编号 JSON 中的 positions 必须为对象。");
        return value;
    }

    private static Dictionary<Guid, int> ParsePositions(JsonElement positionsElement)
    {
        var positions = new Dictionary<Guid, int>();
        foreach (var entry in positionsElement.EnumerateObject())
        {
            if (!Guid.TryParseExact(entry.Name, "D", out var nodeId) || !TopologyTree.IsValidNodeId(nodeId))
                throw new InvalidDataException($"物理编号 JSON 包含非法的 UUID v7 节点键：\"{entry.Name}\"。");
            if (entry.Value.ValueKind != JsonValueKind.Number || !entry.Value.TryGetInt32(out var position))
                throw new InvalidDataException($"节点 {nodeId:D} 的物理编号不是合法整数。");
            if (position < TopologyTree.MinPosition || position > TopologyTree.MaxPosition)
                throw new InvalidDataException($"节点 {nodeId:D} 的物理编号 {position} 超出合法范围 {TopologyTree.MinPosition}..{TopologyTree.MaxPosition}。");
            if (!positions.TryAdd(nodeId, position))
                throw new InvalidDataException($"物理编号 JSON 中存在重复的节点键：{nodeId:D}。");
        }

        return positions;
    }
}
