using Serilog.Events;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Drivers;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>总线只读点位探测与从站扫描诊断记录。</summary>
internal static class ConnectionBusDiagnostics
{
    internal static async Task<ProbeResult> ProbeAsync(
        BusCommunicationService service,
        DriverLibrary drivers,
        DeviceItem item,
        PointArea area,
        int start,
        int count,
        CancellationToken cancellationToken)
    {
        var result = await service.RunExclusiveAsync(item.Device.BusId, pipe => pipe is null
            ? PointProbe.ReadAsync(drivers, service.Connections, item.Device, area, start, count, cancellationToken)
            : PointProbe.ReadAsync(drivers, pipe, item.Device, area, start, count, cancellationToken), cancellationToken);
        // 原始收发字节记入日志供线路排查。
        if (result.Sent.Length > 0)
            AppLog.For("连接").Write(result.Error is null ? LogEventLevel.Information : LogEventLevel.Warning,
                "模块“{Module}”从站 {Station} 读取 {Point} 起 {Count} 个：{Result}。发送 {Sent}，收到 {Received}，用时 {Elapsed:F0} ms",
                item.Name, item.Station, area.Name + start, count, result.Error?.TrimEnd('。') ?? string.Join(" ", result.Values),
                Convert.ToHexString(result.Sent), result.Received.Length == 0 ? "无" : Convert.ToHexString(result.Received),
                result.Elapsed.TotalMilliseconds);
        var probeSeverity = result.Error is null ? BlackBoxSeverity.Info : BlackBoxSeverity.Warning;
        var probeSummary = result.Error is null
            ? $"读取模块“{item.Name}”从站 {item.Station} {area.Name}{start} 起 {count} 个成功（{Math.Max(1, result.Elapsed.TotalMilliseconds):F0} ms）"
            : $"读取模块“{item.Name}”从站 {item.Station} {area.Name}{start} 起 {count} 个失败：{result.Error.TrimEnd('。')}";
        AppBlackBox.Recorder.Record(BlackBoxCategory.Bus, probeSeverity, "Bus.RegisterProbe", probeSummary, item.Device.Id, item.Name);
        return result;
    }

    internal static async Task ScanAsync(
        BusCommunicationService service,
        DriverLibrary drivers,
        BusRow row,
        int from,
        int to,
        TimeSpan timeout,
        Action<ScannedAddress> report,
        CancellationToken token)
    {
        var found = new List<string>();
        var outcome = "未完成";
        var failed = false;
        try
        {
            await service.RunExclusiveAsync(row.Bus.Id, pipe => pipe is null
                ? service.Connections.UseAsync(row.Bus.Id, RunAsync, token) : RunAsync(pipe), token);
            outcome = "完成";
        }
        catch (OperationCanceledException) { outcome = "已停止"; throw; }
        catch { outcome = "失败"; failed = true; throw; }
        finally
        {
            AppLog.For("连接").Information("扫描总线“{Bus}”从站 {From} 至 {To}，{Outcome}，应答 {Count} 个：{Found}",
                row.Name, from, to, outcome, found.Count, found.Count == 0 ? "无" : string.Join("；", found));
            AppBlackBox.Recorder.Record(BlackBoxCategory.Bus, failed ? BlackBoxSeverity.Warning : BlackBoxSeverity.Info,
                "Bus.DeviceScan", $"扫描总线“{row.Name}”从站 {from}–{to} {outcome}，应答 {found.Count} 个", row.Bus.Id, row.Name);
        }

        async Task<bool> RunAsync(IBytePipe pipe)
        {
            await foreach (var item in drivers.ScanAsync(pipe, from, to, timeout, row.Devices.Count == 0, token).ConfigureAwait(false))
            {
                if (item.State != ScanState.Silent)
                    found.Add($"{item.Station?.ToString() ?? "独占"} {string.Join("/", item.Models.Select(model => model.Name))} {item.Detail}");
                report(item);
            }

            return true;
        }
    }
}
