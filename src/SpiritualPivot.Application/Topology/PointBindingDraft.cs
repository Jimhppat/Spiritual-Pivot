using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Application.Topology;

/// <summary>拓扑编辑会话中的点位绑定草稿，顺序即写入顺序。</summary>
internal sealed class PointBindingDraft
{
    private readonly List<PointBinding> _bindings;

    public PointBindingDraft(IReadOnlyList<PointBinding> initial, IReadOnlyList<ChannelTwin> channels, IReadOnlyList<PlcPoint> points)
    {
        PointBinding.Validate(initial, channels, points);
        _bindings = [.. initial];
    }

    public IReadOnlyList<PointBinding> GetAll() => _bindings.AsReadOnly();

    public IReadOnlyList<PointBinding> GetByChannels(IReadOnlySet<Guid> channelIds) =>
        [.. _bindings.Where(binding => channelIds.Contains(binding.ChannelId))];

    public PointBinding? Find(PlcPoint point) => _bindings.Find(binding => binding.Uses(point));

    public void Add(PointBinding binding) => _bindings.Add(binding);

    public bool Replace(PointBinding current, PointBinding next)
    {
        var index = IndexOf(current);
        if (current == next) return false;
        _bindings[index] = next;
        return true;
    }

    public void Delete(PointBinding binding) => _bindings.RemoveAt(IndexOf(binding));

    /// <summary>与这些通道内相邻的绑定交换顺序。</summary>
    public bool Move(PointBinding binding, IReadOnlySet<Guid> channelIds, bool up)
    {
        var index = IndexOf(binding);
        var other = up ? _bindings.FindLastIndex(Math.Max(index - 1, 0), index, item => channelIds.Contains(item.ChannelId))
            : _bindings.FindIndex(index + 1, item => channelIds.Contains(item.ChannelId));
        if (other < 0) return false;
        (_bindings[index], _bindings[other]) = (_bindings[other], _bindings[index]);
        return true;
    }

    /// <summary>移除通道或点位已不存在，以及内容已失效的绑定。</summary>
    public void Prune(IEnumerable<ChannelTwin> channels, IEnumerable<PlcPoint> points)
    {
        var channelIds = channels.Select(channel => channel.Id).ToHashSet();
        var table = points.ToDictionary(point => (point.DeviceId, point.Area, point.Number));
        _bindings.RemoveAll(binding => !channelIds.Contains(binding.ChannelId) ||
            !table.TryGetValue((binding.DeviceId, binding.Area, binding.Number), out var point) || binding.Misfit(point) is not null);
    }

    private int IndexOf(PointBinding binding)
    {
        var index = _bindings.IndexOf(binding);
        return index >= 0 ? index : throw new KeyNotFoundException($"未找到点位 {binding.Address} 的绑定。");
    }
}
