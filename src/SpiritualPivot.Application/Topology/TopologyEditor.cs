using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>
/// 拓扑结构编辑会话协调器：基于单次签出的拓扑快照计算目标子节点数量差异并协调 Kernel 执行增减，显式调用 <see cref="Save"/> 时统一持久化。
/// 控制组和通道与拓扑一起保存，缩减拓扑时同步移除失效的组成员和通道。
/// </summary>
public sealed partial class TopologyEditor
{
    private const string ControlGroupNamePrefix = "控制组";

    private readonly ITopologyProject _project;
    private readonly TopologyTree _snapshot;
    private readonly List<ControlGroup> _controlGroups;
    private BarcodeDefaultProfile _barcodeDefaults;
    private bool _hasChanges;
    private bool _hasTopologyChanges;
    private bool _isCommitted;
    private bool _isFaulted;

    public TopologyEditor(ITopologyProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        _project = project;
        _snapshot = project.SnapshotTree()
            ?? throw new InvalidOperationException("项目返回的拓扑快照不能为 null。");
        _barcodeDefaults = project.GetBarcodeDefaults();
        _barcodeDefaults.Validate();
        _controlGroups = [.. project.GetControlGroups()];
        _buses = [.. project.GetBuses()];
        BusDefinition.Validate(_buses);
        _devices = [.. project.GetDevices()];
        DeviceDefinition.Validate(_devices, _buses);
        ControlGroup.Validate(_snapshot, _controlGroups);
        var channels = project.GetChannels();
        ChannelTwin.Validate(_snapshot, channels);
        _channelsByNode = channels.GroupBy(c => c.NodeId).ToDictionary(g => g.Key, g => g.ToList());
    }

    public TopologyNode Root => _snapshot.Root;

    public TopologyProfile Profile => _snapshot.Profile;

    public BarcodeDefaultProfile BarcodeDefaults => _barcodeDefaults;

    public IReadOnlyList<ControlGroup> ControlGroups => [.. _controlGroups];

    public bool HasChanges => _hasChanges && !_isCommitted;

    public bool CanGenerateRegularTopology =>
        !_isCommitted && !_isFaulted && !_hasTopologyChanges && _snapshot.NodeCount == 1;

    public TopologyNode GetNode(Guid nodeId) => _snapshot.GetNode(nodeId);

    public IReadOnlyList<TopologyNode> GetChildren(Guid parentId) => _snapshot.GetChildren(parentId);

    public IEnumerable<TopologyNode> EnumerateNodes(Guid startNodeId) => _snapshot.EnumerateDepthFirst(startNodeId);

    /// <summary>预览缩减时将被删除的直接子节点及其后代总数，不修改编辑快照。</summary>
    public (IReadOnlyList<TopologyNode> Targets, int DescendantCount) PreviewReduction(Guid parentId, int targetCount) =>
        PreviewReduction(parentId, targetCount, out _);

    public (IReadOnlyList<TopologyNode> Targets, int DescendantCount) PreviewReduction(
        Guid parentId, int targetCount, out int channelCount)
    {
        EnsureSessionEditable();
        var children = GetChildren(parentId);
        ArgumentOutOfRangeException.ThrowIfNegative(targetCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(targetCount, children.Count);

        var targets = GetRemovalTargets(children, children.Count - targetCount);
        channelCount = 0;
        var descendantCount = 0;
        foreach (var target in targets)
        {
            foreach (var node in _snapshot.EnumerateDepthFirst(target.Id))
            {
                if (node.Id != target.Id) descendantCount++;
                channelCount += GetChannelCount(node.Id);
            }
        }
        return (targets, descendantCount);
    }

    /// <summary>仅在空项目上按既定层级生成拓扑，仍由调用方显式保存。</summary>
    public void GenerateRegularTopology(RegularTopologyPlan plan, CancellationToken cancellationToken = default)
    {
        EnsureSessionEditable();
        ArgumentNullException.ThrowIfNull(plan);
        if (!CanGenerateRegularTopology)
            throw new InvalidOperationException("一键拓扑仅适用于没有未保存结构修改的空项目。");

        try
        {
            plan.PopulateEmptyTree(_snapshot, _barcodeDefaults, cancellationToken);
            _hasChanges = true;
            _hasTopologyChanges = true;
        }
        catch
        {
            // 生成撤回失败时禁止提交部分结果。其他修改的未保存状态不受取消影响。
            _isFaulted = _snapshot.NodeCount != 1;
            throw;
        }
    }

    /// <summary>
    /// 将指定父节点的直接子节点总数量调整为 <paramref name="targetCount"/>。
    /// 数量增加时自动分配默认名称并保留已有节点；数量减少时按物理编号从大到小级联删除并返回全部被移除节点；数量不变时不产生修改。
    /// </summary>
    public IReadOnlyList<TopologyNode> SetChildCount(Guid parentId, int targetCount)
    {
        EnsureSessionEditable();

        if (targetCount < 0 || targetCount > TopologyTree.MaxChildrenPerNode)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetCount),
                targetCount,
                $"目标子节点数量必须在 0..{TopologyTree.MaxChildrenPerNode} 范围内。");
        }

        var parent = _snapshot.GetNode(parentId);
        var allowedChildType = Profile.GetAllowedChildType(parent.Type);
        if (allowedChildType is null)
        {
            throw new InvalidOperationException($"节点类型 {parent.Type} 为最低层级，不允许作为可调整子节点的父节点。");
        }

        var currentChildren = _snapshot.GetChildren(parentId);
        var currentCount = currentChildren.Count;

        if (targetCount == currentCount)
        {
            return Array.Empty<TopologyNode>();
        }

        if (targetCount > currentCount)
        {
            AddChildren(parentId, allowedChildType.Value, currentChildren, targetCount - currentCount);
            return Array.Empty<TopologyNode>();
        }

        return RemoveChildren(currentChildren, currentCount - targetCount);
    }

    /// <summary>
    /// 设置节点需要扫描的条码数量（0..64），与子节点数量修改一起在 <see cref="Save"/> 时统一持久化。
    /// </summary>
    public void SetBarcodeCount(Guid nodeId, int barcodeCount) => SetBarcodeCount([nodeId], barcodeCount);

    /// <summary>
    /// 一次性设置多个节点的条码数量。所有目标先完成校验，再修改编辑快照，避免批量操作部分成功。
    /// </summary>
    public int SetBarcodeCount(IEnumerable<Guid> nodeIds, int barcodeCount)
    {
        EnsureSessionEditable();
        ArgumentNullException.ThrowIfNull(nodeIds);

        var ids = nodeIds.Distinct().ToArray();
        if (ids.Length == 0) return 0;
        TopologyTree.ValidateBarcodeCount(NodeType.Cabinet, barcodeCount, nameof(barcodeCount));

        var targets = ids.Select(_snapshot.GetNode).ToArray();
        if (targets.Any(static node => node.Type == NodeType.Project))
            throw new ArgumentException("Project 节点不允许配置条码数量。", nameof(nodeIds));

        var changed = 0;
        foreach (var target in targets)
        {
            if (target.BarcodeCount == barcodeCount) continue;
            _snapshot.SetBarcodeCount(target.Id, barcodeCount);
            changed++;
        }

        if (changed > 0) _hasChanges = true;
        return changed;
    }

    /// <summary>
    /// 更新项目级默认值。默认值只影响之后新增的节点，不覆盖已有节点。
    /// </summary>
    public void SetBarcodeDefaults(BarcodeDefaultProfile defaults)
    {
        EnsureSessionEditable();
        ArgumentNullException.ThrowIfNull(defaults);
        defaults.Validate();

        if (_barcodeDefaults == defaults)
        {
            return;
        }

        _barcodeDefaults = defaults;
        _hasChanges = true;
    }

    /// <summary>
    /// 新建空的控制组。未指定名称时按「控制组01」「控制组02」的顺序取第一个未被占用的名称。
    /// </summary>
    public ControlGroup CreateControlGroup(string? name = null)
    {
        EnsureSessionEditable();

        var groupName = name is null ? NextControlGroupName() : ControlGroup.NormalizeName(name, nameof(name));
        EnsureControlGroupNameAvailable(groupName, exceptGroupId: null);

        var group = new ControlGroup(Guid.CreateVersion7(), groupName, []);
        _controlGroups.Add(group);
        _hasChanges = true;
        return group;
    }

    public void RenameControlGroup(Guid groupId, string name)
    {
        EnsureSessionEditable();

        var index = GetControlGroupIndex(groupId);
        var group = _controlGroups[index];
        var groupName = ControlGroup.NormalizeName(name, nameof(name));
        if (TopologyTree.NameComparer.Equals(group.Name, groupName)) return;

        EnsureControlGroupNameAvailable(groupName, groupId);
        _controlGroups[index] = new ControlGroup(group.Id, groupName, group.MemberIds);
        _hasChanges = true;
    }

    /// <summary>
    /// 删除控制组，原成员及其子树不再属于任何组。
    /// </summary>
    public void DeleteControlGroup(Guid groupId)
    {
        EnsureSessionEditable();

        _controlGroups.RemoveAt(GetControlGroupIndex(groupId));
        _hasChanges = true;
    }

    /// <summary>
    /// 把节点连同整棵子树打包进控制组，返回新加入的节点数。
    /// 节点本身或其子树内的节点原属其他组时一并移入本组；节点已随上级属于其他组时整批拒绝，需先移出上级。
    /// </summary>
    public int AddToControlGroup(Guid groupId, IEnumerable<Guid> nodeIds)
    {
        EnsureSessionEditable();
        ArgumentNullException.ThrowIfNull(nodeIds);

        var targetIndex = GetControlGroupIndex(groupId);
        var targets = nodeIds.Distinct().Select(_snapshot.GetNode).ToArray();
        if (targets.Any(static node => node.Type == NodeType.Project))
            throw new ArgumentException("项目根节点不能加入控制组。", nameof(nodeIds));

        var owners = GetControlGroupOwners();
        var requested = targets.Select(static node => node.Id).ToHashSet();
        var added = new List<Guid>();
        foreach (var node in targets)
        {
            // 同一批里已选中上级时，由上级的子树一并覆盖。
            if (FindCoveringNode(node.ParentId, requested.Contains) is not null) continue;
            if (owners.TryGetValue(node.Id, out var ownerIndex) && ownerIndex == targetIndex) continue;

            if (FindCoveringNode(node.ParentId, owners.ContainsKey) is Guid ancestorId)
            {
                if (owners[ancestorId] == targetIndex) continue;
                throw new InvalidOperationException(
                    $"{DescribeNode(node.Id)} 已随 {DescribeNode(ancestorId)} 属于{_controlGroups[owners[ancestorId]].Name}，" +
                    $"请先将 {DescribeNode(ancestorId)} 移出该组。");
            }

            added.Add(node.Id);
        }

        if (added.Count == 0) return 0;

        // 新成员的整棵子树归入本组，子树内原有的直接成员从各组移除。
        var absorbed = added
            .SelectMany(_snapshot.EnumerateDepthFirst)
            .Select(static node => node.Id)
            .ToHashSet();
        for (var i = 0; i < _controlGroups.Count; i++)
        {
            var group = _controlGroups[i];
            var members = group.MemberIds.Where(id => !absorbed.Contains(id));
            if (i == targetIndex) members = members.Concat(added);
            _controlGroups[i] = new ControlGroup(group.Id, group.Name, members);
        }

        _hasChanges = true;
        return added.Count;
    }

    /// <summary>
    /// 把直接加入控制组的节点移出，子树随之移出，返回移出的节点数。
    /// 只是随上级打包的节点无法单独移出，整批拒绝，需移出其上级。
    /// </summary>
    public int RemoveFromControlGroup(IEnumerable<Guid> nodeIds)
    {
        EnsureSessionEditable();
        ArgumentNullException.ThrowIfNull(nodeIds);

        var targets = nodeIds.Distinct().Select(_snapshot.GetNode).ToArray();
        var owners = GetControlGroupOwners();
        var removed = targets.Where(node => owners.ContainsKey(node.Id)).Select(static node => node.Id).ToHashSet();
        foreach (var node in targets)
        {
            if (removed.Contains(node.Id)) continue;
            if (FindCoveringNode(node.ParentId, owners.ContainsKey) is Guid ancestorId && !removed.Contains(ancestorId))
            {
                throw new InvalidOperationException(
                    $"{DescribeNode(node.Id)} 随 {DescribeNode(ancestorId)} 属于{_controlGroups[owners[ancestorId]].Name}，" +
                    $"请移出 {DescribeNode(ancestorId)}。");
            }
        }

        if (removed.Count == 0) return 0;

        for (var i = 0; i < _controlGroups.Count; i++)
        {
            var group = _controlGroups[i];
            if (group.MemberIds.Any(removed.Contains))
                _controlGroups[i] = new ControlGroup(group.Id, group.Name, group.MemberIds.Where(id => !removed.Contains(id)));
        }

        _hasChanges = true;
        return removed.Count;
    }

    /// <summary>
    /// 返回节点所属的控制组：节点本身或某个上级被加入的组；不属于任何组时返回 null。
    /// </summary>
    public ControlGroup? FindControlGroup(Guid nodeId)
    {
        _snapshot.GetNode(nodeId);
        var owners = GetControlGroupOwners();
        return FindCoveringNode(nodeId, owners.ContainsKey) is Guid memberId ? _controlGroups[owners[memberId]] : null;
    }

    /// <summary>
    /// 按前序深度优先顺序返回控制组覆盖的全部节点（成员及其整棵子树），供一起控制时使用。
    /// </summary>
    public IReadOnlyList<TopologyNode> GetControlGroupNodes(Guid groupId) =>
        _controlGroups[GetControlGroupIndex(groupId)].GetNodes(_snapshot);

    /// <summary>
    /// 提交当前编辑会话：存在修改时将原始签出快照交由持久化层一次性保存，无修改时不触发持久化，成功后结束当前编辑会话。
    /// </summary>
    public void Save()
    {
        EnsureSessionEditable();

        if (_hasChanges)
        {
            _project.Save(_snapshot, _barcodeDefaults, [.. _controlGroups],
                _channelsByNode.Values.SelectMany(list => list).ToArray(), _buses.ToArray(), _devices.ToArray());
        }

        _isCommitted = true;
    }

    private void AddChildren(
        Guid parentId,
        NodeType childType,
        IReadOnlyList<TopologyNode> existingChildren,
        int addCount)
    {
        var existingNames = new HashSet<string>(existingChildren.Count + addCount, TopologyTree.NameComparer);
        foreach (var child in existingChildren)
        {
            existingNames.Add(child.Name);
        }

        var prefix = RegularTopologyPlan.GetDefaultNamePrefix(childType);
        var nextSequence = 1;

        try
        {
            for (var i = 0; i < addCount; i++)
            {
                string nextName;
                do
                {
                    nextName = $"{prefix}{nextSequence:D2}";
                    nextSequence++;
                }
                while (!existingNames.Add(nextName));

                _snapshot.AddNode(parentId, childType, nextName, _barcodeDefaults.Get(childType));
            }

            _hasChanges = true;
            _hasTopologyChanges = true;
        }
        catch
        {
            // 批量变更中途异常可能导致快照处于部分修改状态，标记会话失效以防后续误提交。
            _isFaulted = true;
            throw;
        }
    }

    // 预览与实际删除共享选择规则，不依赖视图顺序、UUID 或名称。
    private TopologyNode[] GetRemovalTargets(IReadOnlyList<TopologyNode> existingChildren, int removeCount) =>
        existingChildren
            .OrderByDescending(child => _snapshot.GetPosition(child.Id))
            .Take(removeCount)
            .ToArray();

    private IReadOnlyList<TopologyNode> RemoveChildren(
        IReadOnlyList<TopologyNode> existingChildren,
        int removeCount)
    {
        var targetsToRemove = GetRemovalTargets(existingChildren, removeCount);
        var removedNodes = new List<TopologyNode>(removeCount);

        try
        {
            foreach (var target in targetsToRemove)
            {
                var removedSubtree = _snapshot.RemoveNode(target.Id);
                removedNodes.AddRange(removedSubtree);
            }

            foreach (var node in removedNodes) _channelsByNode.Remove(node.Id);

            var pruned = ControlGroup.RemoveMissingMembers(_controlGroups, _snapshot);
            if (!ReferenceEquals(pruned, _controlGroups))
            {
                _controlGroups.Clear();
                _controlGroups.AddRange(pruned);
            }

            _hasChanges = true;
            _hasTopologyChanges = true;
            return Array.AsReadOnly(removedNodes.ToArray());
        }
        catch
        {
            _isFaulted = true;
            throw;
        }
    }

    private void EnsureSessionEditable()
    {
        if (_isCommitted)
        {
            throw new InvalidOperationException("当前编辑会话已提交结束，禁止再次修改或重复提交，请重新创建 TopologyEditor。");
        }

        if (_isFaulted)
        {
            throw new InvalidOperationException("当前编辑会话在批量修改中途发生异常并已失效，禁止继续修改或提交，请重新创建 TopologyEditor。");
        }
    }

    private int GetControlGroupIndex(Guid groupId)
    {
        var index = _controlGroups.FindIndex(group => group.Id == groupId);
        return index >= 0 ? index : throw new KeyNotFoundException($"未找到指定控制组：{groupId:D}。");
    }

    // 直接成员到所在控制组下标的映射；成员互不重叠，每个节点至多出现一次。
    private Dictionary<Guid, int> GetControlGroupOwners()
    {
        var owners = new Dictionary<Guid, int>();
        for (var i = 0; i < _controlGroups.Count; i++)
        {
            foreach (var memberId in _controlGroups[i].MemberIds)
                owners.Add(memberId, i);
        }

        return owners;
    }

    // 从 startId 起（含自身）向上查找第一个满足条件的节点。
    private Guid? FindCoveringNode(Guid? startId, Func<Guid, bool> matches)
    {
        for (var id = startId; id is Guid current; id = _snapshot.GetNode(current).ParentId)
        {
            if (matches(current)) return current;
        }

        return null;
    }

    private void EnsureControlGroupNameAvailable(string name, Guid? exceptGroupId)
    {
        if (_controlGroups.Any(group => group.Id != exceptGroupId && TopologyTree.NameComparer.Equals(group.Name, name)))
            throw new InvalidOperationException($"已存在同名控制组 \"{name}\"。");
    }

    private string NextControlGroupName()
    {
        var names = _controlGroups.Select(static group => group.Name).ToHashSet(TopologyTree.NameComparer);
        for (var sequence = 1; ; sequence++)
        {
            var name = $"{ControlGroupNamePrefix}{sequence:D2}";
            if (!names.Contains(name)) return name;
        }
    }

    // 用「柜体01/层02」这样的路径描述节点，便于在提示里区分同名节点。
    private string DescribeNode(Guid nodeId)
    {
        var names = new Stack<string>();
        for (var node = _snapshot.GetNode(nodeId); node.ParentId is Guid parentId; node = _snapshot.GetNode(parentId))
            names.Push(node.Name);

        return string.Join("/", names);
    }
}
