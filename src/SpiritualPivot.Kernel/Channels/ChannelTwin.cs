using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Kernel.Channels;

/// <summary>挂载在物理节点上的独立逻辑通道。</summary>
public sealed record ChannelTwin
{
    public ChannelTwin(Guid id, Guid nodeId, string name, ChannelFunction function = ChannelFunction.None)
    {
        if (!TopologyTree.IsValidNodeId(id))
            throw new ArgumentException("通道标识必须是合法的 UUID v7。", nameof(id));
        TopologyTree.ValidateNodeId(nodeId, nameof(nodeId));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("通道名称不能为空或纯空白。", nameof(name));

        Id = id;
        NodeId = nodeId;
        Name = name.Trim();
        Function = function;
    }

    public Guid Id { get; }
    public Guid NodeId { get; }
    public string Name { get; }

    /// <summary>用来做什么，旧项目的通道为“未选功能”。</summary>
    public ChannelFunction Function { get; init; }

    public static void Validate(TopologyTree tree, IReadOnlyList<ChannelTwin> channels)
    {
        var ids = new HashSet<Guid>();
        var names = new HashSet<(Guid NodeId, string Name)>();
        foreach (var channel in channels)
        {
            if (channel is null)
                throw new InvalidOperationException("通道列表中不能包含空项。");
            if (!tree.TryGetNode(channel.NodeId, out var owner) || owner.Type == NodeType.Project)
                throw new InvalidOperationException($"通道“{channel.Name}”必须归属于现有物理节点。");
            if (!ids.Add(channel.Id) || tree.TryGetNode(channel.Id, out _))
                throw new InvalidOperationException($"通道标识重复：{channel.Id:D}。");
            if (!names.Add((channel.NodeId, channel.Name)))
                throw new InvalidOperationException($"节点“{owner.Name}”下存在同名通道“{channel.Name}”。");
        }
    }
}
