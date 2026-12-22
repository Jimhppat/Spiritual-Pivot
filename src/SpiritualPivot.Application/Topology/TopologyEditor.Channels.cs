using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

public sealed partial class TopologyEditor
{
    // 仅为实际存在通道的节点分配列表，树展开时按节点直接读取。
    private readonly Dictionary<Guid, List<ChannelTwin>> _channelsByNode;

    public IReadOnlyList<ChannelTwin> GetChannels(Guid nodeId)
    {
        _snapshot.GetNode(nodeId);
        return _channelsByNode.TryGetValue(nodeId, out var list) ? list.AsReadOnly() : [];
    }

    public int GetChannelCount(Guid nodeId) => _channelsByNode.GetValueOrDefault(nodeId)?.Count ?? 0;

    /// <summary>范围内还没有通道的产品位，供批量新增使用。</summary>
    public IReadOnlyList<TopologyNode> GetProductPositionsWithoutChannel(Guid scopeNodeId) =>
        [.. _snapshot.EnumerateDepthFirst(scopeNodeId)
            .Where(node => node.Type == NodeType.ProductPosition && GetChannelCount(node.Id) == 0)];

    public ChannelTwin CreateChannel(Guid nodeId, string? name = null)
    {
        EnsureSessionEditable();
        if (_snapshot.GetNode(nodeId).Type == NodeType.Project)
            throw new ArgumentException("项目根节点不能添加通道。", nameof(nodeId));

        var list = _channelsByNode.GetValueOrDefault(nodeId) ?? [];
        if (name is null)
        {
            var names = list.Select(c => c.Name).ToHashSet(TopologyTree.NameComparer);
            var sequence = 1;
            do { name = $"通道{sequence++:D2}"; } while (names.Contains(name));
        }

        var channel = new ChannelTwin(Guid.CreateVersion7(), nodeId, name);
        EnsureChannelNameAvailable(list, channel);
        list.Add(channel);
        _channelsByNode[nodeId] = list;
        _hasChanges = true;
        return channel;
    }

    public void RenameChannel(Guid nodeId, Guid channelId, string name)
    {
        EnsureSessionEditable();
        var (list, index) = FindChannel(nodeId, channelId);
        var renamed = new ChannelTwin(channelId, nodeId, name);
        if (list[index] == renamed) return;
        EnsureChannelNameAvailable(list, renamed);
        list[index] = renamed;
        _hasChanges = true;
    }

    public void DeleteChannel(Guid nodeId, Guid channelId)
    {
        EnsureSessionEditable();
        var (list, index) = FindChannel(nodeId, channelId);
        list.RemoveAt(index);
        if (list.Count == 0) _channelsByNode.Remove(nodeId);
        _hasChanges = true;
    }

    private (List<ChannelTwin> List, int Index) FindChannel(Guid nodeId, Guid channelId)
    {
        if (_channelsByNode.TryGetValue(nodeId, out var list))
        {
            var index = list.FindIndex(c => c.Id == channelId);
            if (index >= 0) return (list, index);
        }
        throw new KeyNotFoundException($"该节点下找不到通道：{channelId:D}。");
    }

    private static void EnsureChannelNameAvailable(List<ChannelTwin> list, ChannelTwin candidate)
    {
        if (list.Any(c => c.Id != candidate.Id && TopologyTree.NameComparer.Equals(c.Name, candidate.Name)))
            throw new InvalidOperationException($"该节点下已存在同名通道“{candidate.Name}”。");
    }
}
