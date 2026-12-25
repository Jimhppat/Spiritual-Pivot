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

/// <summary>可以映射的模块和它的路数。</summary>
public sealed record LineModule(DeviceDefinition Device, int LineCount);

/// <summary>批量映射的预排结果，有冲突或路数不够时不能使用。</summary>
/// <param name="Conflicts">要用的路已被范围外的通道占用。</param>
/// <param name="Unplaced">排不下的通道数。</param>
public sealed record ChannelBindingPlan(IReadOnlyList<ChannelBinding> Bindings, IReadOnlyList<ChannelBinding> Conflicts, int Unplaced)
{
    public bool CanApply => Bindings.Count > 0 && Conflicts.Count == 0 && Unplaced == 0;

    /// <summary>从起始路依次往下排，一个模块排满接下一个。</summary>
    public static ChannelBindingPlan Create(IReadOnlyList<Guid> channels, IReadOnlyList<LineModule> modules,
        Guid startDevice, int startLine, IEnumerable<ChannelBinding> current)
    {
        var slots = modules.SkipWhile(module => module.Device.Id != startDevice)
            .SelectMany((module, index) => Enumerable.Range(1, module.LineCount)
                .Skip(index == 0 ? startLine - 1 : 0).Select(line => (module.Device.Id, Line: line)))
            .Take(channels.Count).ToArray();
        var moving = channels.ToHashSet();
        var occupied = current.Where(item => !moving.Contains(item.ChannelId)).ToDictionary(item => (item.DeviceId, item.Line));
        return new([.. slots.Select((slot, index) => new ChannelBinding(channels[index], slot.Id, slot.Line))],
            [.. slots.Where(occupied.ContainsKey).Select(slot => occupied[slot])], channels.Count - slots.Length);
    }
}
