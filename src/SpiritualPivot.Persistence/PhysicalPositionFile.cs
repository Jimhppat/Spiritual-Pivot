using System.Buffers;
using System.Diagnostics;
using System.Text.Json;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>
/// 负责物理编号 JSON 文件的路径配对、严格校验读写以及基于临时文件的原子替换与回滚。
/// </summary>
internal static class PhysicalPositionFile
{
    private const string ProjectIdPropertyName = "projectId";
    private const string PositionsPropertyName = "positions";
    private const string CompanionExtension = ".positions.json";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true
    };

    private static readonly JsonDocumentOptions ReaderOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow
    };

    /// <summary>
    /// 根据项目 SQLite 数据库文件路径生成一一对应的物理编号 JSON 文件路径。
    /// </summary>
    public static string GetCompanionPath(string databaseFilePath)
    {
        if (string.IsNullOrWhiteSpace(databaseFilePath))
        {
            throw new ArgumentException("数据库文件路径不能为空或纯空白。", nameof(databaseFilePath));
        }

        var fullPath = Path.GetFullPath(databaseFilePath);
        var directory = Path.GetDirectoryName(fullPath);
        var fileStem = Path.GetFileNameWithoutExtension(fullPath);

        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(fileStem))
        {
            throw new ArgumentException($"无效的项目数据库文件路径：{databaseFilePath}。", nameof(databaseFilePath));
        }

        return Path.Combine(directory, $"{fileStem}{CompanionExtension}");
    }

    /// <summary>
    /// 将物理编号映射写入目标目录的临时文件并强制刷盘，同时返回写入的原始字节序列以供提交前一致性核对。
    /// </summary>
    public static (string TempPath, byte[] WrittenBytes) WriteToTempFile(
        string targetJsonPath,
        Guid projectId,
        IReadOnlyDictionary<Guid, int> positions)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString(ProjectIdPropertyName, projectId.ToString("D"));
            writer.WriteStartObject(PositionsPropertyName);

            var orderedEntries = positions.OrderBy(static pair => pair.Key.ToString("D"), StringComparer.Ordinal);
            foreach (var pair in orderedEntries)
            {
                writer.WriteNumber(pair.Key.ToString("D"), pair.Value);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.Flush();
        }

        var writtenBytes = buffer.WrittenSpan.ToArray();
        var tempPath = $"{targetJsonPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            using var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.SequentialScan);

            stream.Write(writtenBytes);
            stream.Flush(flushToDisk: true);
            return (tempPath, writtenBytes);
        }
        catch (Exception primaryEx)
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception cleanupEx)
                {
                    throw new AggregateException(
                        $"写入临时 JSON 文件失败且清理临时文件 \"{tempPath}\" 也失败。",
                        primaryEx,
                        cleanupEx);
                }
            }

            throw;
        }
    }

    /// <summary>
    /// 读取并严格校验物理编号 JSON 文件，禁止在文件缺失或损坏时静默重建物理编号。
    /// </summary>
    public static (Guid ProjectId, Dictionary<Guid, int> Positions) ReadAndValidate(string jsonFilePath)
    {
        var (projectId, positions, _) = ReadAndValidateWithBytes(jsonFilePath);
        return (projectId, positions);
    }

    /// <summary>
    /// 单次读取并严格校验物理编号 JSON 文件，同时返回原始字节快照供提交前 CAS 比对复用。
    /// </summary>
    public static (Guid ProjectId, Dictionary<Guid, int> Positions, byte[] RawBytes) ReadAndValidateWithBytes(
        string jsonFilePath)
    {
        if (!File.Exists(jsonFilePath))
        {
            throw new FileNotFoundException(
                $"物理编号 JSON 文件缺失：{jsonFilePath}。禁止静默重新分配物理编号。",
                jsonFilePath);
        }

        byte[] content = File.ReadAllBytes(jsonFilePath);
        if (content.Length == 0)
        {
            throw new InvalidDataException($"物理编号 JSON 文件为空：{jsonFilePath}。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(content, ReaderOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"物理编号 JSON 文件损坏或语法非法：{jsonFilePath}。", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("物理编号 JSON 根节点必须为对象。");
            }

            Guid? projectId = null;
            JsonElement? positionsElement = null;

            foreach (var property in root.EnumerateObject())
            {
                if (property.NameEquals(ProjectIdPropertyName))
                {
                    if (projectId is not null)
                    {
                        throw new InvalidDataException($"物理编号 JSON 包含重复的 {ProjectIdPropertyName} 字段。");
                    }

                    if (property.Value.ValueKind != JsonValueKind.String ||
                        !Guid.TryParseExact(property.Value.GetString(), "D", out var parsedProjectId) ||
                        !TopologyTree.IsValidNodeId(parsedProjectId))
                    {
                        throw new InvalidDataException("物理编号 JSON 中的 projectId 不是合法的 RFC 9562 UUID v7。");
                    }

                    projectId = parsedProjectId;
                }
                else if (property.NameEquals(PositionsPropertyName))
                {
                    if (positionsElement is not null)
                    {
                        throw new InvalidDataException($"物理编号 JSON 包含重复的 {PositionsPropertyName} 字段。");
                    }

                    if (property.Value.ValueKind != JsonValueKind.Object)
                    {
                        throw new InvalidDataException("物理编号 JSON 中的 positions 必须为对象。");
                    }

                    positionsElement = property.Value;
                }
                else
                {
                    throw new InvalidDataException($"物理编号 JSON 包含未知字段：\"{property.Name}\"。");
                }
            }

            if (projectId is null)
            {
                throw new InvalidDataException("物理编号 JSON 缺少 projectId 字段。");
            }

            if (positionsElement is null)
            {
                throw new InvalidDataException("物理编号 JSON 缺少 positions 字段。");
            }

            var positions = new Dictionary<Guid, int>();
            foreach (var entry in positionsElement.Value.EnumerateObject())
            {
                if (!Guid.TryParseExact(entry.Name, "D", out var nodeId) ||
                    !TopologyTree.IsValidNodeId(nodeId))
                {
                    throw new InvalidDataException($"物理编号 JSON 包含非法的 UUID v7 节点键：\"{entry.Name}\"。");
                }

                if (entry.Value.ValueKind != JsonValueKind.Number || !entry.Value.TryGetInt32(out var position))
                {
                    throw new InvalidDataException($"节点 {nodeId:D} 的物理编号不是合法整数。");
                }

                if (position < TopologyTree.MinPosition || position > TopologyTree.MaxPosition)
                {
                    throw new InvalidDataException(
                        $"节点 {nodeId:D} 的物理编号 {position} 超出合法范围 {TopologyTree.MinPosition}..{TopologyTree.MaxPosition}。");
                }

                if (!positions.TryAdd(nodeId, position))
                {
                    throw new InvalidDataException($"物理编号 JSON 中存在重复的节点键：{nodeId:D}。");
                }
            }

            return (projectId.Value, positions, content);
        }
    }

    /// <summary>
    /// 使用临时文件原子替换现有 JSON 文件，并将旧文件保存至备份路径以便冲突核对或事务提交失败时恢复。
    /// </summary>
    public static void ReplaceAtomically(string tempFilePath, string targetFilePath, string backupFilePath)
    {
        File.Replace(tempFilePath, targetFilePath, backupFilePath, ignoreMetadataErrors: true);
    }

    /// <summary>
    /// 在确认目标 JSON 文件尚未被更新的外部写入覆盖的前提下，安全恢复替换前的备份文件；
    /// 若目标已被外部再次修改或删除，则保留备份文件并明确报告冲突，绝不盲目覆盖外部修改。
    /// </summary>
    public static void RestoreBackupIfTargetUnchanged(
        string backupFilePath,
        string targetFilePath,
        ReadOnlySpan<byte> expectedTargetBytes)
    {
        if (!File.Exists(backupFilePath))
        {
            throw new FileNotFoundException($"无法恢复物理编号 JSON，备份文件不存在：{backupFilePath}。", backupFilePath);
        }

        if (!File.Exists(targetFilePath))
        {
            throw new InvalidDataException(
                $"回滚恢复时目标 JSON 文件已不存在，已保留原始备份供人工恢复：{backupFilePath}。");
        }

        var currentTargetBytes = File.ReadAllBytes(targetFilePath);
        if (!currentTargetBytes.AsSpan().SequenceEqual(expectedTargetBytes))
        {
            throw new InvalidDataException(
                $"回滚恢复时检测到目标 JSON 文件在替换后又发生外部修改，为避免覆盖较新外部修改已保留备份文件：{backupFilePath}。");
        }

        var restoreVerifyPath = $"{targetFilePath}.{Guid.NewGuid():N}.restorechk";
        File.Replace(backupFilePath, targetFilePath, restoreVerifyPath, ignoreMetadataErrors: true);

        var replacedTargetBytes = File.ReadAllBytes(restoreVerifyPath);
        if (!replacedTargetBytes.AsSpan().SequenceEqual(expectedTargetBytes))
        {
            throw new InvalidDataException(
                $"回滚替换瞬间检测到目标 JSON 文件存在更新的外部修改，已将该外部版本保留在：{restoreVerifyPath}。");
        }

        File.Delete(restoreVerifyPath);
    }

    /// <summary>
    /// 事务提交成功后的备份清理：失败时保留备份文件并通过 .NET 原生 Trace 记录诊断警告，绝不向调用方传播业务失败异常。
    /// </summary>
    public static bool CleanupBackupAfterCommit(string backupFilePath)
    {
        if (!File.Exists(backupFilePath))
        {
            return true;
        }

        try
        {
            File.Delete(backupFilePath);
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning(
                $"[SpiritualPivot] 事务已成功提交，但清理物理编号备份文件失败（已保留备份文件）：{backupFilePath}。原因：{ex}");
            return false;
        }
    }
}
