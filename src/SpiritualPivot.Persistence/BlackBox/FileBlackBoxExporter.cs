using System.Diagnostics;
using System.Text;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Persistence.BlackBox;

/// <summary>黑匣子快照原子文件导出器（JSON / CSV）。</summary>
public sealed class FileBlackBoxExporter(TimeProvider? timeProvider = null) : IBlackBoxExporter
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task<BlackBoxExportResult> ExportAsync(
        IReadOnlyList<BlackBoxEvent> events,
        string filePath,
        BlackBoxExportFormat format,
        Guid? runId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("导出文件路径不能为空。", nameof(filePath));

        var fullPath = Path.GetFullPath(filePath);
        var exportedAt = _time.GetUtcNow();
        var (content, encoding) = format switch
        {
            BlackBoxExportFormat.Json => (BlackBoxFormatter.FormatJson(events, exportedAt, runId), Utf8NoBom),
            BlackBoxExportFormat.Csv => (BlackBoxFormatter.FormatCsv(events), Utf8WithBom),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "不支持的导出格式。")
        };

        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var preamble = encoding.GetPreamble();
                if (preamble.Length > 0) await stream.WriteAsync(preamble, cancellationToken).ConfigureAwait(false);
                await stream.WriteAsync(encoding.GetBytes(content), cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, fullPath, overwrite: true);
            return new BlackBoxExportResult(fullPath, format, events.Count, exportedAt);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); }
                catch (Exception ex) { Trace.TraceWarning("[SpiritualPivot] 清理导出临时文件失败：{0}，原因：{1}", tempPath, ex.Message); }
            }
        }
    }
}
