using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Application.Devices;

/// <summary>通道接在哪个模块的第几路，一个通道对一路。</summary>
public sealed record ChannelBinding(Guid ChannelId, Guid DeviceId, int Line)
{
    /// <summary>不检查路数上限，缺少驱动时也能打开项目。</summary>
    public static void Validate(IReadOnlyCollection<ChannelBinding> bindings,
        IEnumerable<ChannelTwin> channels, IEnumerable<DeviceDefinition> devices)
    {
        if (bindings.Count == 0) return;
        var names = channels.ToDictionary(channel => channel.Id, channel => channel.Name);
        var modules = devices.ToDictionary(device => device.Id, device => device.Name);
        var mapped = new HashSet<Guid>();
        var lines = new Dictionary<(Guid DeviceId, int Line), string>();
        foreach (var (channelId, deviceId, line) in bindings)
        {
            if (!names.TryGetValue(channelId, out var channel)) throw new InvalidOperationException("通道映射指向不存在的通道。");
            if (!modules.TryGetValue(deviceId, out var module)) throw new InvalidOperationException($"通道“{channel}”映射的模块不存在。");
            if (line < 1) throw new InvalidOperationException($"通道“{channel}”映射的路号应为正整数。");
            if (!mapped.Add(channelId)) throw new InvalidOperationException($"通道“{channel}”重复映射。");
            if (!lines.TryAdd((deviceId, line), channel))
                throw new InvalidOperationException($"模块“{module}”第 {line} 路已被通道“{lines[(deviceId, line)]}”使用。");
        }
    }

    /// <summary>去掉通道或模块已不存在的映射，并固定顺序。</summary>
    public static IReadOnlyList<ChannelBinding> Retain(IEnumerable<ChannelBinding> bindings,
        IEnumerable<ChannelTwin> channels, IEnumerable<DeviceDefinition> devices)
    {
        var (channelIds, deviceIds) = (channels.Select(channel => channel.Id).ToHashSet(), devices.Select(device => device.Id).ToHashSet());
        return Sort(bindings.Where(item => channelIds.Contains(item.ChannelId) && deviceIds.Contains(item.DeviceId)));
    }

    public static IReadOnlyList<ChannelBinding> Sort(IEnumerable<ChannelBinding> bindings) =>
        Array.AsReadOnly(bindings.OrderBy(item => item.DeviceId).ThenBy(item => item.Line).ThenBy(item => item.ChannelId).ToArray());
}
