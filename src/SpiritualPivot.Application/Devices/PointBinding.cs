using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Application.Devices;

/// <summary>通道控制的一个 PLC 点位，开始和停止时各写什么。</summary>
/// <param name="OnStart">点表中的名称、ON、OFF 或实际值，为空则不写。</param>
/// <param name="OnStop">写法同上。</param>
public sealed record PointBinding(Guid ChannelId, Guid DeviceId, string Area, int Number, string OnStart, string OnStop)
{
    public string Address => $"{Area}{Number}";

    public bool Uses(PlcPoint point) => (point.DeviceId, point.Area, point.Number) == (DeviceId, Area, Number);

    /// <summary>按点位表校验内容，并改成统一写法。</summary>
    /// <exception cref="ArgumentException">点位不能下发，或内容不对。</exception>
    public static PointBinding Create(Guid channelId, PlcPoint point, string? onStart, string? onStop)
    {
        if (!PointControl.Supports(point))
            throw new ArgumentException($"点位 {point.Address} 不能下发，只能绑定读写的开关量或 16 位整数。");
        var (start, stop) = (Normalize(point, "开始", onStart), Normalize(point, "停止", onStop));
        if (start.Length + stop.Length == 0) throw new ArgumentException("开始和停止至少要填一项。");
        return new(channelId, point.DeviceId, point.Area, point.Number, start, stop);
    }

    /// <summary>绑定不适用于这个点位时返回原因。</summary>
    public string? Misfit(PlcPoint point)
    {
        try
        {
            Create(ChannelId, point, OnStart, OnStop);
            return null;
        }
        catch (ArgumentException ex) { return ex.Message; }
    }

    /// <summary>校验通道、点位和内容，一个点位只能绑定一次。</summary>
    public static void Validate(IEnumerable<PointBinding> bindings, IEnumerable<ChannelTwin> channels, IEnumerable<PlcPoint> points)
    {
        var channelIds = channels.Select(channel => channel.Id).ToHashSet();
        var table = points.ToDictionary(point => (point.DeviceId, point.Area, point.Number));
        var used = new HashSet<(Guid, string, int)>();
        foreach (var binding in bindings)
        {
            var key = (binding.DeviceId, binding.Area, binding.Number);
            if (!channelIds.Contains(binding.ChannelId)) throw new InvalidOperationException($"点位 {binding.Address} 绑定的通道不存在。");
            if (!table.TryGetValue(key, out var point)) throw new InvalidOperationException($"绑定的点位 {binding.Address} 不在点位表中。");
            if (!used.Add(key)) throw new InvalidOperationException($"点位 {binding.Address} 重复绑定。");
            if (binding.Misfit(point) is { } reason) throw new InvalidOperationException($"点位 {binding.Address} 的绑定无效：{reason}");
        }
    }

    private static string Normalize(PlcPoint point, string moment, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        try { return PointControl.FromText(point, text.Trim()).Name; }
        catch (ArgumentException ex) { throw new ArgumentException($"{moment}时写的“{text.Trim()}”不对，{ex.Message}", ex); }
    }
}
