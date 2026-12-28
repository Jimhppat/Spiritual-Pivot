using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>记住写入值的虚拟 PLC，不经过通讯。</summary>
internal sealed class VirtualPlc : IPointAccess
{
    private readonly Lock _gate = new();
    private readonly List<PointPreset> _written = [];

    public volatile bool IsOnline = true;
    public volatile int Value;
    // 收到后自己清零，读回来总是 0。
    public volatile bool ClearsItself;
    // 写入要等它完成才应答。
    public volatile Task Hold = Task.CompletedTask;

    public IReadOnlyList<PointPreset> Written
    {
        get { lock (_gate) return [.. _written]; }
    }

    public Task<string?> ReadAsync(DeviceDefinition device, IReadOnlyList<PlcPoint> points,
        Func<IReadOnlyList<PointSample>, bool> report, CancellationToken cancellationToken)
    {
        var online = IsOnline;
        report([new(points[0], online ? [(ushort)Value] : null)]);
        return Task.FromResult(online ? null : "没有应答");
    }

    public async Task<PointWriteResult> WriteAsync(DeviceDefinition device, PlcPoint point, PointPreset command)
    {
        lock (_gate) _written.Add(command);
        await Hold;
        if (!IsOnline) return new(false, PointReply.Missing, "没有应答", [], []);
        if (ClearsItself) return new(command.Value == 0, PointReply.Accepted, "PLC 已应答", [], []);
        Value = command.Value;
        return new(true, PointReply.Accepted, "读回一致", [], []);
    }
}
