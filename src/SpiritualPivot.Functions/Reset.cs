using System.Diagnostics;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Functions;

/// <summary>复位：写一次 1，点表有 0 的随后写回 0。</summary>
public sealed class Reset
{
    // 只有写回 0 会重试，信号停在 1 比多写一次更危险。
    private const int ReleaseAttempts = 3;

    private readonly IPointAccess _access;
    private readonly DeviceDefinition _device;
    private readonly PlcPoint _point;
    private readonly PointPreset _signal;
    private readonly PointPreset? _release;
    private readonly TimeSpan _hold;

    private Reset(IPointAccess access, DeviceDefinition device, PlcPoint point, TimeSpan hold)
    {
        (_access, _device, _point, _hold) = (access, device, point, hold);
        (_signal, _release) = (PointFunctions.ResetOf(point)!, PointFunctions.ReleaseOf(point));
    }

    /// <param name="hold">写回 0 之前保持多久，默认 0.5 秒。</param>
    /// <exception cref="ArgumentException">点位的功能不是复位信号。</exception>
    public static Reset Open(IPointAccess access, DeviceDefinition device, PlcPoint point, TimeSpan? hold = null)
    {
        if (point.Function != PointFunction.Reset) throw new ArgumentException($"点位 {point.Address} 的功能不是复位信号。", nameof(point));
        if (PointFunctions.Misfit(point) is { } reason) throw new ArgumentException(reason, nameof(point));
        return new(access, device, point, hold ?? TimeSpan.FromMilliseconds(500));
    }

    /// <summary>发出一次复位信号，不能同时调用两次。</summary>
    /// <returns>没有成功的原因，成功时为空。</returns>
    public async Task<string?> RunAsync()
    {
        string? error;
        try { error = await SendAsync().ConfigureAwait(false); }
        catch (InvalidOperationException ex) { error = ex.Message; }

        var title = $"模块“{_device.Name}”的点位 {_point.Address}“{_point.Name}”";
        if (error is null) Trace.TraceInformation("[SpiritualPivot] {0}已发出复位信号。", title);
        else Trace.TraceWarning("[SpiritualPivot] {0}复位失败：{1}", title, error);
        return error;
    }

    private async Task<string?> SendAsync()
    {
        if (_release is not null && await PrepareAsync(_release).ConfigureAwait(false) is { } blocked) return blocked;

        var result = await WriteAsync(_signal).ConfigureAwait(false);
        if (result.Reply is PointReply.NotSent or PointReply.Rejected) return result.Message;
        // PLC 可能收到后自己清零，读回不是 1 也算发出。
        var error = result.IsConfirmed || result.Reply == PointReply.Accepted
            ? null : "PLC 没有正常应答，不确定有没有复位，请核对设备。";
        if (_release is null) return error;

        // 没有应答也可能已经写入，同样要写回 0。
        await Task.Delay(_hold).ConfigureAwait(false);
        return await ReleaseAsync(_release).ConfigureAwait(false) is { } stuck
            ? $"{error}信号没有写回 0，可能还停在 1，请核对设备。{stuck}" : error;
    }

    /// <summary>信号已停在 1 时先写回 0，否则 PLC 没有反应。</summary>
    private async Task<string?> PrepareAsync(PointPreset release)
    {
        ushort[]? raw = null;
        string? error;
        try
        {
            error = await _access.ReadAsync(_device, [_point], samples =>
            {
                raw = samples[0].Raw;
                return true;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { error = ex.Message; }

        if (raw is null) return $"没有复位，读不到点位。{error}";
        if (raw[0] != _signal.Value) return null;
        return await ReleaseAsync(release).ConfigureAwait(false) is { } stuck
            ? $"没有复位，信号停在 1，没有写回 0。{stuck}" : null;
    }

    private async Task<string?> ReleaseAsync(PointPreset release)
    {
        var error = "";
        for (var attempt = 0; attempt < ReleaseAttempts; attempt++)
        {
            try
            {
                var result = await WriteAsync(release).ConfigureAwait(false);
                if (result.IsConfirmed) return null;
                error = result.Message;
            }
            catch (InvalidOperationException ex) { error = ex.Message; }
        }

        return error;
    }

    private async Task<PointWriteResult> WriteAsync(PointPreset option)
    {
        try { return await _access.WriteAsync(_device, _point, option).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            return new(false, PointReply.Missing, ex.Message, [], []);
        }
    }
}
