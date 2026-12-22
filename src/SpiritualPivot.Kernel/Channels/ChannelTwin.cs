using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Kernel.Channels;

/// <summary>物理节点上的独立逻辑通道。名称可改，身份和归属不随显示顺序变化。</summary>
public sealed record ChannelTwin
{
    public ChannelTwin(Guid id, Guid nodeId, string name)
    {
        if (!TopologyTree.IsValidNodeId(id))
            throw new ArgumentException("通道标识必须是合法的 UUID v7。", nameof(id));
        TopologyTree.ValidateNodeId(nodeId, nameof(nodeId));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("通道名称不能为空或纯空白。", nameof(name));

        Id = id;
        NodeId = nodeId;
        Name = name.Trim();
    }

    public Guid Id { get; }
    public Guid NodeId { get; }
    public string Name { get; }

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
