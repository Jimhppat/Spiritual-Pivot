using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Application.Topology;

/// <summary>拓扑编辑会话中的通道映射草稿。</summary>
internal sealed class ChannelBindingDraft
{
    private readonly ChannelDraft _channels;
    private readonly BusDeviceDraft _devices;

    public ChannelBindingDraft(ChannelDraft channels, BusDeviceDraft devices, IEnumerable<ChannelBinding> initial)
    {
        (_channels, _devices) = (channels, devices);
        Items = ChannelBinding.Sort(initial);
        ChannelBinding.Validate(Items, channels.GetAll(), devices.Devices);
    }

    /// <summary>全部映射，按模块和路号排列。</summary>
    public IReadOnlyList<ChannelBinding> Items { get; private set; }

    /// <summary>有冲突时全部不改。</summary>
    public bool Set(IReadOnlyCollection<ChannelBinding> bindings)
    {
        var moving = bindings.Select(item => item.ChannelId).ToHashSet();
        var next = ChannelBinding.Sort(Items.Where(item => !moving.Contains(item.ChannelId)).Concat(bindings));
        ChannelBinding.Validate(next, _channels.GetAll(), _devices.Devices);
        if (next.SequenceEqual(Items)) return false;
        Items = next;
        return true;
    }

    public bool Remove(IEnumerable<Guid> channelIds)
    {
        var ids = channelIds.ToHashSet();
        var next = ChannelBinding.Sort(Items.Where(item => !ids.Contains(item.ChannelId)));
        if (next.Count == Items.Count) return false;
        Items = next;
        return true;
    }

    /// <summary>去掉通道或模块已不存在的映射。</summary>
    public void Prune() => Items = ChannelBinding.Retain(Items, _channels.GetAll(), _devices.Devices);

    /// <summary>换功能后模块做不了的映射，缺少驱动的不算。</summary>
    public IReadOnlyList<ChannelBinding> FindUnsuitable(
        IReadOnlyDictionary<Guid, ChannelFunction> functions, Func<DeviceDefinition, DeviceModel> modelOf)
    {
        var models = _devices.Devices.ToDictionary(device => device.Id, modelOf);
        return [.. Items.Where(item => functions.TryGetValue(item.ChannelId, out var function) && function != ChannelFunction.None &&
            models[item.DeviceId] is { IsMissing: false } model && !model.Supports(function))];
    }

    /// <summary>已映射的路和功能，新型号都要有。</summary>
    public void EnsureFits(Guid deviceId, DeviceModel model)
    {
        var channels = _channels.GetAll().ToDictionary(channel => channel.Id);
        foreach (var binding in Items.Where(item => item.DeviceId == deviceId).OrderByDescending(item => item.Line))
        {
            var function = channels[binding.ChannelId].Function;
            var reason = binding.Line > model.LineCount ? $"新型号没有第 {binding.Line} 路，但它已映射给通道。"
                : function != ChannelFunction.None && !model.Supports(function)
                    ? $"新型号不能做“{ChannelFunctions.TextOf(function)}”，但第 {binding.Line} 路已映射给这个功能的通道。" : null;
            if (reason is not null) throw new InvalidOperationException($"{reason}请先在“通道映射”页解除。");
        }
    }
}
