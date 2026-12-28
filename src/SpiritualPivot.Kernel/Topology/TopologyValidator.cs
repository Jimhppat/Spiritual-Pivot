namespace SpiritualPivot.Kernel.Topology;

/// <summary>拓扑树结构、层级与物理编号校验器。</summary>
internal static class TopologyValidator
{
    public static void ValidateStructure(
        TopologyNode root,
        TopologyProfile profile,
        Dictionary<Guid, TopologyNode> nodesById,
        Dictionary<Guid, List<Guid>> childrenByParent,
        Dictionary<Guid, int> positions)
    {
        ValidateRootAndPositions(root, nodesById, positions);
        ValidateAllNodes(profile, nodesById);
        ValidateReachabilityAndSiblings(root, nodesById, childrenByParent, positions);
    }

    private static void ValidateRootAndPositions(
        TopologyNode root,
        Dictionary<Guid, TopologyNode> nodesById,
        Dictionary<Guid, int> positions)
    {
        if (!TopologyTree.IsValidNodeId(root.Id) || root.Type != NodeType.Project || root.ParentId is not null)
            throw new InvalidOperationException("根节点必须为合法的 UUID v7 Project 节点且 ParentId 为 null。");

        if (!nodesById.TryGetValue(root.Id, out var storedRoot) || !ReferenceEquals(storedRoot, root))
            throw new InvalidOperationException("根节点未包含在拓扑节点集合中。");

        if (positions.ContainsKey(root.Id))
            throw new InvalidOperationException("Project 根节点为逻辑节点，不允许配置物理编号。");

        foreach (var nodeId in positions.Keys)
        {
            if (!nodesById.ContainsKey(nodeId))
                throw new InvalidOperationException($"物理编号映射包含不存在的节点 Id：{nodeId:D}。");
        }

        var expected = nodesById.Count - 1;
        if (positions.Count != expected)
            throw new InvalidOperationException($"物理编号数量与物理节点数量不匹配：期望 {expected}，实际 {positions.Count}。");
    }

    private static void ValidateAllNodes(TopologyProfile profile, Dictionary<Guid, TopologyNode> nodesById)
    {
        var rootCount = 0;
        foreach (var node in nodesById.Values)
        {
            ValidateNodeAttributes(node);
            if (node.Type == NodeType.Project || node.ParentId is null)
            {
                if (node.Type != NodeType.Project || node.ParentId is not null)
                    throw new InvalidOperationException($"节点 {node.Id:D} 的根节点属性不一致。");
                rootCount++;
                continue;
            }

            ValidateParentLink(profile, nodesById, node);
        }

        if (rootCount != 1)
            throw new InvalidOperationException($"项目拓扑必须且只能包含一个 Project 根节点，当前数量：{rootCount}。");
    }

    private static void ValidateNodeAttributes(TopologyNode node)
    {
        if (!TopologyTree.IsValidNodeId(node.Id))
            throw new InvalidOperationException($"节点 {node.Id:D} 不符合 RFC 9562 UUID v7 约束。");

        if (!Enum.IsDefined(node.Type))
            throw new InvalidOperationException($"节点 {node.Id:D} 包含非法类型：{node.Type}。");

        if (string.IsNullOrWhiteSpace(node.Name) || !TopologyTree.NameComparer.Equals(node.Name, node.Name.Trim()))
            throw new InvalidOperationException($"节点 {node.Id:D} 名称非法或包含未清理的首尾空白。");

        if (node.BarcodeCount < 0 || node.BarcodeCount > TopologyTree.MaxBarcodesPerNode ||
            (node.Type == NodeType.Project && node.BarcodeCount != 0))
            throw new InvalidOperationException($"节点 {node.Id:D} 的条码数量 {node.BarcodeCount} 非法。");
    }

    private static void ValidateParentLink(
        TopologyProfile profile,
        Dictionary<Guid, TopologyNode> nodesById,
        TopologyNode node)
    {
        var parentId = node.ParentId!.Value;
        if (parentId == node.Id)
            throw new InvalidOperationException($"节点 {node.Id:D} 不允许将自身作为父节点。");

        if (!nodesById.TryGetValue(parentId, out var parent))
            throw new InvalidOperationException($"节点 {node.Id:D} 缺少有效父节点 {parentId:D}。");

        if (!profile.CanHaveChildType(parent.Type, node.Type))
            throw new InvalidOperationException(
                $"非法父子节点关系：{parent.Type}（{parent.Id:D}）不允许包含 {node.Type}（{node.Id:D}）。");
    }

    private static void ValidateReachabilityAndSiblings(
        TopologyNode root,
        Dictionary<Guid, TopologyNode> nodesById,
        Dictionary<Guid, List<Guid>> childrenByParent,
        Dictionary<Guid, int> positions)
    {
        var visited = new HashSet<Guid>(nodesById.Count) { root.Id };
        var queue = new Queue<Guid>();
        queue.Enqueue(root.Id);
        var siblingNames = new HashSet<string>(TopologyTree.NameComparer);
        Span<bool> usedPositions = stackalloc bool[TopologyTree.MaxPosition + 1];

        while (queue.Count > 0)
        {
            var currentId = queue.Dequeue();
            var childIds = childrenByParent[currentId];
            if (childIds.Count > TopologyTree.MaxChildrenPerNode)
                throw new InvalidOperationException(
                    $"父节点 {currentId:D} 的直接子节点数量为 {childIds.Count}，超过上限 {TopologyTree.MaxChildrenPerNode}。");

            ValidateChildren(currentId, childIds, nodesById, positions, visited, siblingNames, usedPositions, queue);
        }

        if (visited.Count != nodesById.Count)
            throw new InvalidOperationException(
                $"检测到孤立节点或循环引用：节点总数 {nodesById.Count}，自根节点可达 {visited.Count}。");
    }

    private static void ValidateChildren(
        Guid parentId,
        List<Guid> childIds,
        Dictionary<Guid, TopologyNode> nodesById,
        Dictionary<Guid, int> positions,
        HashSet<Guid> visited,
        HashSet<string> siblingNames,
        Span<bool> usedPositions,
        Queue<Guid> queue)
    {
        siblingNames.Clear();
        usedPositions.Clear();

        foreach (var childId in childIds)
        {
            if (!visited.Add(childId))
                throw new InvalidOperationException($"拓扑树存在循环引用或重复挂载节点：{childId:D}。");

            var child = nodesById[childId];
            TopologyTree.EnsureSameKind(nodesById[parentId], nodesById[childIds[0]].Type, child.Type);
            if (!siblingNames.Add(child.Name))
                throw new InvalidOperationException($"父节点 {parentId:D} 下存在重名子节点 \"{child.Name}\"。");

            if (!positions.TryGetValue(childId, out var position))
                throw new InvalidOperationException($"物理节点 {childId:D}（{child.Name}）缺失物理编号。");

            if (position < TopologyTree.MinPosition || position > TopologyTree.MaxPosition)
                throw new InvalidOperationException(
                    $"物理节点 {childId:D} 的物理编号 {position} 超出合法范围 {TopologyTree.MinPosition}..{TopologyTree.MaxPosition}。");

            if (usedPositions[position])
                throw new InvalidOperationException($"父节点 {parentId:D} 下存在重复的物理编号：{position}。");

            usedPositions[position] = true;
            queue.Enqueue(childId);
        }
    }
}
