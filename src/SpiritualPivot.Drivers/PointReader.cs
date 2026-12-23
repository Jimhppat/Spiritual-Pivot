using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Drivers;

/// <summary>一个点位的读数，没有读到时为空。</summary>
public readonly record struct PointText(PlcPoint Point, string? Text);

/// <summary>按点位表读 PLC，只读不写。</summary>
public static class PointReader
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan RecoveryLimit = TimeSpan.FromSeconds(2);

    /// <summary>读一轮，每次请求之间让出总线。</summary>
    /// <param name="report">每次请求后回报，返回 false 时结束本轮。可能不在界面线程。</param>
    /// <returns>出错原因，全部读到时为空。</returns>
    /// <exception cref="InvalidOperationException">总线没有打开。</exception>
    public static async Task<string?> ReadAsync(IBusCommunicationService service, DriverLibrary drivers, DeviceDefinition device,
        IReadOnlyList<PlcPoint> points, Func<IReadOnlyList<PointText>, bool> report, CancellationToken cancellationToken)
    {
        var blocks = PointReading.Plan(points, drivers.AreasOf(device), PointProbe.MaxCount);
        string? error = null;
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var result = await service.RunExclusiveAsync(device.BusId, pipe => pipe is null
                ? throw new InvalidOperationException("总线没有打开，请先开机，或在“连接管理”中连接。")
                : ReadBlockAsync(drivers, pipe, device, block, isolate: block.Count == 1 || block == blocks[0], cancellationToken),
                cancellationToken).ConfigureAwait(false);
            if (result.Error is null)
            {
                if (report([.. block.Points.Select(point => new PointText(point,
                    PointReading.TextOf(point, [.. result.Values.Skip(point.Number - block.Start).Take(point.Length)])))])) continue;
                break;
            }

            // 被拒绝只影响这一段；没有应答时后面的也读不到，本轮不再请求。
            error ??= $"{block.Area.Name}{block.Start} 起 {block.Count} 个没有读到：{result.Error}";
            var lost = result.IsRejected ? block.Points : blocks.Skip(i).SelectMany(item => item.Points);
            if (!report([.. lost.Select(point => new PointText(point, null))]) || !result.IsRejected) break;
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
