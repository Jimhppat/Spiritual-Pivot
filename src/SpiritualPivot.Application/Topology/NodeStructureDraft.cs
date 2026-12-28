using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>移除一批节点会影响到的数量。</summary>
public readonly record struct RemovalImpact(int Nodes, int Channels, int Points, int GroupMembers);

/// <summary>增减节点，并同步清理挂在节点上的配置。</summary>
internal sealed class NodeStructureDraft(
    TopologyTree snapshot, ChannelDraft channels, ChannelBindingDraft bindings, BusDeviceDraft busDevices,
    params NodeGroupDraft[] groupings)
{
    /// <summary>缩减到指定数量时，物理编号最大的先移除。</summary>
    public TopologyNode[] GetTrailing(Guid parentId, int removeCount) =>
        [.. snapshot.GetChildren(parentId).OrderByDescending(child => snapshot.GetPosition(child.Id)).Take(removeCount)];

    /// <summary>统计移除这些节点及全部下级的影响。</summary>
    public RemovalImpact Measure(IEnumerable<TopologyNode> targets)
    {
        var points = busDevices.Points.Where(point => point.NodeId.HasValue).ToLookup(point => point.NodeId!.Value);
        var members = groupings.SelectMany(draft => draft.Groups).SelectMany(group => group.MemberIds).ToLookup(id => id);
        var (nodeCount, channelCount, pointCount, memberCount) = (0, 0, 0, 0);
        foreach (var node in targets.SelectMany(target => snapshot.EnumerateDepthFirst(target.Id)))
        {
            nodeCount++;
            channelCount += channels.GetCount(node.Id);
            pointCount += points[node.Id].Count();
            memberCount += members[node.Id].Count();
        }

        return new(nodeCount, channelCount, pointCount, memberCount);
    }

    public void Add(Guid parentId, NodeType type, int count, int barcodeCount)
    {
        var names = snapshot.GetChildren(parentId).Select(child => child.Name).ToHashSet(TopologyTree.NameComparer);
        var label = NodeTypes.LabelOf(type);
        var sequence = 1;
        for (var i = 0; i < count; i++)
        {
            string name;
            do { name = $"{label}{sequence++:D2}"; } while (!names.Add(name));
            snapshot.AddNode(parentId, type, name, barcodeCount);
        }
    }

    /// <summary>移除节点及全部下级，返回移除的节点。</summary>
    public IReadOnlyList<TopologyNode> Remove(IEnumerable<TopologyNode> targets)
    {
        var removed = targets.SelectMany(target => snapshot.RemoveNode(target.Id)).ToArray();
        channels.RemoveByNodes(removed);
        bindings.Prune();
        busDevices.ReleaseOwners(PointOwnerKind.Physical, removed.Select(node => node.Id));
        foreach (var draft in groupings) draft.PruneMissing();
        return Array.AsReadOnly(removed);
    }
}
