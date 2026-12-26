using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Drivers;

/// <summary>按点位表读 PLC，只读不写。</summary>
internal static class PointReader
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan RecoveryLimit = TimeSpan.FromSeconds(2);

    public static async Task<string?> ReadAsync(IBusCommunicationService service, DriverLibrary drivers, DeviceDefinition device,
        IReadOnlyList<PlcPoint> points, Func<IReadOnlyList<PointSample>, bool> report, CancellationToken cancellationToken)
    {
        var blocks = PointReading.Plan(points, drivers.AreasOf(device), PointProbe.MaxCount);
        string? error = null;
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var result = await service.RunExclusiveAsync(device.BusId, pipe => pipe is null
                ? throw new InvalidOperationException("总线没有打开，请先开机，或在“连接管理”中连接。")
                : ReadBlockAsync(drivers, pipe, device, block, isolate: block.Count == 1 || i == 0, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            if (result.Error is null && result.Values.Count >= block.Count)
            {
                if (report([.. block.Points.Select(point => new PointSample(point,
                    [.. result.Values.Skip((point.Number - block.Start) / block.Area.Step).Take(point.Length)]))])) continue;
                break;
            }

            // 被拒绝只影响这一段；没有应答或数据不足时本轮不再继续请求。
            var reason = result.Error ?? $"返回数据不足，期望 {block.Count} 个，实际 {result.Values.Count} 个。";
            error ??= $"{block.Area.Name}{block.Start} 起 {block.Count} 个没有读到：{reason}";
            var lost = result.IsRejected ? block.Points : blocks.Skip(i).SelectMany(item => item.Points);
            if (!report([.. lost.Select(point => new PointSample(point, null))]) || !result.IsRejected) break;
        }

        return error;
    }

    // 应答不带编号，上一轮或识别请求的迟到应答可能被当成这次的，先清空。
    private static async Task<ProbeResult> ReadBlockAsync(DriverLibrary drivers, IBytePipe pipe, DeviceDefinition device,
        PointBlock block, bool isolate, CancellationToken cancellationToken)
    {
        if (isolate)
        {
            try { await BusSilence.WaitAsync(pipe, Quiet, RecoveryLimit, TimeProvider.System, cancellationToken).ConfigureAwait(false); }
            catch (IOException ex) { return new ProbeResult([], ex.Message, [], [], TimeSpan.Zero); }
        }

        return await PointProbe.ReadAsync(drivers, pipe, device, block.Area, block.Start, block.Count, cancellationToken).ConfigureAwait(false);
    }
}
