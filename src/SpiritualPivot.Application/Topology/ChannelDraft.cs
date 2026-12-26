using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>拓扑编辑会话中的逻辑通道草稿。</summary>
internal sealed class ChannelDraft
{
    private readonly TopologyTree _snapshot;
    private readonly Dictionary<Guid, List<ChannelTwin>> _channelsByNode;

    public ChannelDraft(TopologyTree snapshot, IReadOnlyList<ChannelTwin> initial)
    {
        _snapshot = snapshot;
        ChannelTwin.Validate(_snapshot, initial);
        _channelsByNode = initial.GroupBy(c => c.NodeId).ToDictionary(g => g.Key, g => g.ToList());
    }

    public IReadOnlyList<ChannelTwin> GetAll() => _channelsByNode.Values.SelectMany(list => list).ToArray();

    public IReadOnlyList<ChannelTwin> GetByNode(Guid nodeId)
    {
        _snapshot.GetNode(nodeId);
        return _channelsByNode.TryGetValue(nodeId, out var list) ? list.AsReadOnly() : [];
    }

    public int GetCount(Guid nodeId) => _channelsByNode.GetValueOrDefault(nodeId)?.Count ?? 0;

    /// <summary>范围内通道数不足的产品位，按物理顺序。</summary>
    public IReadOnlyList<TopologyNode> GetProductPositionsBelow(Guid scopeNodeId, int channelCount) =>
        [.. _snapshot.EnumerateDepthFirst(scopeNodeId)
            .Where(node => node.Type == NodeType.ProductPosition && GetCount(node.Id) < channelCount)];

    public ChannelTwin Create(Guid nodeId, string? name)
    {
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
        EnsureNameAvailable(list, channel);
        list.Add(channel);
        _channelsByNode[nodeId] = list;
        return channel;
    }

    public bool Rename(Guid nodeId, Guid channelId, string name)
    {
        var (list, index) = Find(nodeId, channelId);
        var renamed = new ChannelTwin(channelId, nodeId, name, list[index].Function);
        if (list[index] == renamed) return false;
        EnsureNameAvailable(list, renamed);
        list[index] = renamed;
        return true;
    }

    /// <summary>按通道标识修改功能，不存在时全部不改。</summary>
    public bool SetFunctions(IReadOnlyDictionary<Guid, ChannelFunction> functions)
    {
        var channels = GetAll().ToDictionary(channel => channel.Id);
        if (functions.Keys.FirstOrDefault(id => !channels.ContainsKey(id)) is var missing && missing != default)
            throw new KeyNotFoundException($"找不到通道：{missing:D}。");
        var changed = functions.Where(item => channels[item.Key].Function != item.Value).ToArray();
        foreach (var (id, function) in changed)
        {
            var (list, index) = Find(channels[id].NodeId, id);
            list[index] = list[index] with { Function = function };
        }
        return changed.Length > 0;
    }

    public void Delete(Guid nodeId, Guid channelId)
    {
        var (list, index) = Find(nodeId, channelId);
        list.RemoveAt(index);
        if (list.Count == 0) _channelsByNode.Remove(nodeId);
    }

    public void RemoveByNodes(IEnumerable<TopologyNode> nodes)
    {
        foreach (var node in nodes) _channelsByNode.Remove(node.Id);
    }

    private (List<ChannelTwin> List, int Index) Find(Guid nodeId, Guid channelId)
    {
        if (_channelsByNode.TryGetValue(nodeId, out var list))
        {
            var index = list.FindIndex(c => c.Id == channelId);
            if (index >= 0) return (list, index);
        }

        throw new KeyNotFoundException($"该节点下找不到通道：{channelId:D}。");
    }

    private static void EnsureNameAvailable(List<ChannelTwin> list, ChannelTwin candidate)
    {
        if (list.Any(c => c.Id != candidate.Id && TopologyTree.NameComparer.Equals(c.Name, candidate.Name)))
            throw new InvalidOperationException($"该节点下已存在同名通道“{candidate.Name}”。");
    }
}
