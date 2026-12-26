using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>项目拓扑、节点分组、通道与总线编辑会话。</summary>
public sealed class TopologyEditor
{
    private readonly ITopologyProject _project;
    private readonly TopologyTree _snapshot;
    private readonly NodeGroupDraft _controlGroups;
    private readonly NodeGroupDraft _temperatureZones;
    private readonly ChannelDraft _channels;
    private readonly BusDeviceDraft _busDevices;
    private IReadOnlyList<ChannelBinding> _bindings;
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
        _controlGroups = new NodeGroupDraft(NodeGroupKind.Control, _snapshot, project.GetControlGroups());
        _temperatureZones = new NodeGroupDraft(NodeGroupKind.TemperatureZone, _snapshot, project.GetTemperatureZones());
        _channels = new ChannelDraft(_snapshot, project.GetChannels());
        _busDevices = new BusDeviceDraft(project.GetBuses(), project.GetDevices(), project.GetPoints());
        _bindings = ChannelBinding.Sort(project.GetChannelBindings());
        ChannelBinding.Validate(_bindings, _channels.GetAll(), _busDevices.Devices);
    }

    public TopologyNode Root => _snapshot.Root;
    public TopologyProfile Profile => _snapshot.Profile;
    public BarcodeDefaultProfile BarcodeDefaults => _barcodeDefaults;
    public bool HasChanges => _hasChanges && !_isCommitted;
    public bool CanGenerateRegularTopology =>
        !_isCommitted && !_isFaulted && !_hasTopologyChanges && _snapshot.NodeCount == 1;

    public TopologyNode GetNode(Guid nodeId) => _snapshot.GetNode(nodeId);
    public IReadOnlyList<TopologyNode> GetChildren(Guid parentId) => _snapshot.GetChildren(parentId);
    public IEnumerable<TopologyNode> EnumerateNodes(Guid startNodeId) => _snapshot.EnumerateDepthFirst(startNodeId);

    public (IReadOnlyList<TopologyNode> Targets, int DescendantCount) PreviewReduction(Guid parentId, int targetCount) =>
        PreviewReduction(parentId, targetCount, out _);

    public (IReadOnlyList<TopologyNode> Targets, int DescendantCount) PreviewReduction(
        Guid parentId, int targetCount, out int channelCount)
        => PreviewReduction(parentId, targetCount, out channelCount, out _);

    public (IReadOnlyList<TopologyNode> Targets, int DescendantCount) PreviewReduction(
        Guid parentId, int targetCount, out int channelCount, out int releasedPointCount)
    {
        EnsureSessionEditable();
        var children = GetChildren(parentId);
        ArgumentOutOfRangeException.ThrowIfNegative(targetCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(targetCount, children.Count);

        var targets = GetRemovalTargets(children, children.Count - targetCount);
        channelCount = 0;
        releasedPointCount = 0;
        var points = _busDevices.Points.Where(point => point.NodeId.HasValue).ToLookup(point => point.NodeId!.Value);
        var descendantCount = 0;
        foreach (var target in targets)
        {
            foreach (var node in _snapshot.EnumerateDepthFirst(target.Id))
            {
                if (node.Id != target.Id) descendantCount++;
                channelCount += _channels.GetCount(node.Id);
                releasedPointCount += points[node.Id].Count();
            }
        }

        return (targets, descendantCount);
    }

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
            _isFaulted = _snapshot.NodeCount != 1;
            throw;
        }
    }

    public IReadOnlyList<TopologyNode> SetChildCount(Guid parentId, int targetCount)
    {
        EnsureSessionEditable();
        if (targetCount < 0 || targetCount > TopologyTree.MaxChildrenPerNode)
            throw new ArgumentOutOfRangeException(
                nameof(targetCount), targetCount, $"目标子节点数量必须在 0..{TopologyTree.MaxChildrenPerNode} 范围内。");

        var parent = _snapshot.GetNode(parentId);
        var allowedChildType = Profile.GetAllowedChildType(parent.Type)
            ?? throw new InvalidOperationException($"节点类型 {parent.Type} 为最低层级，不允许作为可调整子节点的父节点。");

        var currentChildren = _snapshot.GetChildren(parentId);
        if (targetCount == currentChildren.Count) return Array.Empty<TopologyNode>();
        if (targetCount > currentChildren.Count)
        {
            AddChildren(parentId, allowedChildType, currentChildren, targetCount - currentChildren.Count);
            return Array.Empty<TopologyNode>();
        }

        return RemoveChildren(currentChildren, currentChildren.Count - targetCount);
    }

    public void SetBarcodeCount(Guid nodeId, int barcodeCount) => SetBarcodeCount([nodeId], barcodeCount);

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

    public void SetBarcodeDefaults(BarcodeDefaultProfile defaults)
    {
        EnsureSessionEditable();
        ArgumentNullException.ThrowIfNull(defaults);
        defaults.Validate();
        if (_barcodeDefaults == defaults) return;
        _barcodeDefaults = defaults;
        _hasChanges = true;
    }

    public IReadOnlyList<NodeGroup> GetGroups(NodeGroupKind kind) => Draft(kind).Groups;
    public LogicalTree GetLogicalTree(NodeGroupKind kind) => Draft(kind).Tree;
    public NodeGroup CreateGroup(NodeGroupKind kind, string? name = null) => Edit(() => Draft(kind).Create(name));
    public NodeGroup CreateChildGroup(NodeGroupKind kind, Guid parentId, string? name = null) =>
        Edit(() => Draft(kind).Create(name, parentId));
    public void MoveGroup(NodeGroupKind kind, Guid groupId, Guid? parentId) =>
        EditIfChanged(() => Draft(kind).Move(groupId, parentId));
    public void RenameGroup(NodeGroupKind kind, Guid groupId, string name) =>
        EditIfChanged(() => Draft(kind).Rename(groupId, name));
    public void DeleteGroup(NodeGroupKind kind, Guid groupId) => Edit(() =>
    {
        Draft(kind).Delete(groupId);
        _busDevices.ReleaseOwners(kind == NodeGroupKind.Control ? PointOwnerKind.Control : PointOwnerKind.TemperatureZone, [groupId]);
    });
    public int AddToGroup(NodeGroupKind kind, Guid groupId, IEnumerable<Guid> nodeIds) =>
        EditCount(() => Draft(kind).AddNodes(groupId, nodeIds));
    public int RemoveFromGroup(NodeGroupKind kind, IEnumerable<Guid> nodeIds) =>
        EditCount(() => Draft(kind).RemoveNodes(nodeIds));
    public NodeGroup? FindGroup(NodeGroupKind kind, Guid nodeId) => Draft(kind).FindByNode(nodeId);
    public IReadOnlyList<TopologyNode> GetGroupNodes(NodeGroupKind kind, Guid groupId) => Draft(kind).GetNodes(groupId);

    public IReadOnlyList<ChannelTwin> GetChannels(Guid nodeId) => _channels.GetByNode(nodeId);
    public int GetChannelCount(Guid nodeId) => _channels.GetCount(nodeId);
    public IReadOnlyList<TopologyNode> GetProductPositionsBelow(Guid scopeNodeId, int channelCount) =>
        _channels.GetProductPositionsBelow(scopeNodeId, channelCount);
    public ChannelTwin CreateChannel(Guid nodeId, string? name = null) => Edit(() => _channels.Create(nodeId, name));
    public void RenameChannel(Guid nodeId, Guid channelId, string name) =>
        EditIfChanged(() => _channels.Rename(nodeId, channelId, name));
    public void DeleteChannel(Guid nodeId, Guid channelId) => Edit(() =>
    {
        _channels.Delete(nodeId, channelId);
        PruneBindings();
    });

    /// <summary>全部通道映射，按模块和路号排列。</summary>
    public IReadOnlyList<ChannelBinding> GetChannelBindings() => _bindings;

    /// <summary>一次映射一个或多个通道，有冲突时全部不改。</summary>
    public void SetChannelBindings(IReadOnlyCollection<ChannelBinding> bindings) => EditIfChanged(() =>
    {
        var moving = bindings.Select(item => item.ChannelId).ToHashSet();
        var next = ChannelBinding.Sort(_bindings.Where(item => !moving.Contains(item.ChannelId)).Concat(bindings));
        ChannelBinding.Validate(next, _channels.GetAll(), _busDevices.Devices);
        if (next.SequenceEqual(_bindings)) return false;
        _bindings = next;
        return true;
    });

    public void ClearChannelBinding(Guid channelId) => EditIfChanged(() =>
    {
        var next = ChannelBinding.Sort(_bindings.Where(item => item.ChannelId != channelId));
        if (next.Count == _bindings.Count) return false;
        _bindings = next;
        return true;
    });

    private void PruneBindings() =>
        _bindings = ChannelBinding.Retain(_bindings, _channels.GetAll(), _busDevices.Devices);

    public IReadOnlyList<BusDefinition> GetBuses() => _busDevices.Buses;
    public BusDefinition CreateBus(string name, BusEndpoint endpoint, BusTimeouts? timeouts = null) =>
        Edit(() => _busDevices.CreateBus(name, endpoint, timeouts));
    public void RenameBus(Guid id, string name) => EditIfChanged(() => _busDevices.RenameBus(id, name));
    public void UpdateBus(BusDefinition bus) => EditIfChanged(() => _busDevices.UpdateBus(bus));
    public void DeleteBus(Guid id) => Edit(() =>
    {
        _busDevices.DeleteBus(id);
        PruneBindings();
    });

    public IReadOnlyList<DeviceDefinition> GetDevices() => _busDevices.Devices;
    public IReadOnlyList<DeviceDefinition> CreateDevices(
        Guid busId, DeviceModel model, string name, int station = 1, int count = 1) =>
        Edit(() => _busDevices.CreateDevices(busId, model, name, station, count));
    /// <param name="lineCount">换型号时填新型号的路数，已映射的路超出时拒绝。</param>
    public void UpdateDevice(DeviceDefinition device, int? lineCount = null) => EditIfChanged(() =>
    {
        if (_bindings.LastOrDefault(item => item.DeviceId == device.Id && item.Line > lineCount) is { } binding)
            throw new InvalidOperationException($"新型号没有第 {binding.Line} 路，但它已映射给通道。请先在“通道映射”页解除。");
        return _busDevices.UpdateDevice(device);
    });
    public void DeleteDevice(Guid id) => Edit(() =>
    {
        _busDevices.DeleteDevice(id);
        PruneBindings();
    });

    public IReadOnlyList<PlcPoint> GetPoints(Guid deviceId) => _busDevices.GetPoints(deviceId);
    public void AddPoint(PlcPoint point, PlcPoint? before = null) => EditIfChanged(() =>
    {
        ValidateOwners([point]);
        return _busDevices.AddPoint(point, before);
    });

    public void UpdatePoint(PlcPoint current, PlcPoint next) => EditIfChanged(() =>
    {
        if (current.PointId.HasValue && next.PointId != current.PointId)
            throw new InvalidOperationException("编辑点位不能更换点位标识。");
        ValidateOwners([next]);
        return _busDevices.UpdatePoint(current, next);
    });

    public PlcPoint SetPointOwner(PlcPoint point, PointOwner? owner, PointRole role = PointRole.None)
    {
        var next = point.Bind(owner, role);
        UpdatePoint(point, next);
        return next;
    }
    /// <summary>把点位绑定到温区，为空时解除。</summary>
    /// <returns>更新后的点位。</returns>
    public PlcPoint SetPointZone(PlcPoint point, Guid? zoneId)
    {
        if (point.Owner is { Kind: not PointOwnerKind.TemperatureZone })
            throw new InvalidOperationException("请在点位表中修改已有归属。");
        if (zoneId is not Guid id) return SetPointOwner(point, null);
        if (!_temperatureZones.Groups.Any(zone => zone.Id == id)) throw new KeyNotFoundException("未找到指定温区。");
        return SetPointOwner(point, new PointOwner(PointOwnerKind.TemperatureZone, id), point.Role);
    }
    public void DeletePoints(Guid deviceId, IReadOnlyCollection<PlcPoint> points) =>
        EditIfChanged(() => _busDevices.DeletePoints(deviceId, points));
    /// <summary>整表替换一台 PLC 的点表。</summary>
    public void ReplacePoints(Guid deviceId, IReadOnlyList<PlcPoint> points) => EditIfChanged(() =>
    {
        ValidateOwners(points);
        return _busDevices.ReplacePoints(deviceId, points);
    });

    private void ValidateOwners(IReadOnlyList<PlcPoint> points) =>
        PointBindings.ValidateOwners(points, _snapshot, _controlGroups.Groups, _temperatureZones.Groups);

    public void Save()
    {
        EnsureSessionEditable();
        if (_hasChanges)
        {
            _project.Save(_snapshot, _barcodeDefaults, _controlGroups.Groups, _temperatureZones.Groups,
                _channels.GetAll(), _busDevices.Buses, _busDevices.Devices, _busDevices.Points, _bindings);
        }

        _isCommitted = true;
    }

    private NodeGroupDraft Draft(NodeGroupKind kind) => kind switch
    {
        NodeGroupKind.Control => _controlGroups,
        NodeGroupKind.TemperatureZone => _temperatureZones,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知的分组用途。")
    };

    private T Edit<T>(Func<T> action)
    {
        EnsureSessionEditable();
        var value = action();
        _hasChanges = true;
        return value;
    }

    private void Edit(Action action)
    {
        EnsureSessionEditable();
        action();
        _hasChanges = true;
    }

    private void EditIfChanged(Func<bool> action)
    {
        EnsureSessionEditable();
        if (action()) _hasChanges = true;
    }

    private int EditCount(Func<int> action)
    {
        EnsureSessionEditable();
        var count = action();
        if (count > 0) _hasChanges = true;
        return count;
    }

    private void AddChildren(Guid parentId, NodeType childType, IReadOnlyList<TopologyNode> existing, int addCount)
    {
        var existingNames = new HashSet<string>(existing.Count + addCount, TopologyTree.NameComparer);
        foreach (var child in existing) existingNames.Add(child.Name);

        var prefix = RegularTopologyPlan.GetDefaultNamePrefix(childType);
        var nextSequence = 1;
        try
        {
            for (var i = 0; i < addCount; i++)
            {
                string nextName;
                do { nextName = $"{prefix}{nextSequence++:D2}"; } while (!existingNames.Add(nextName));
                _snapshot.AddNode(parentId, childType, nextName, _barcodeDefaults.Get(childType));
            }

            _hasChanges = true;
            _hasTopologyChanges = true;
        }
        catch { _isFaulted = true; throw; }
    }

    private TopologyNode[] GetRemovalTargets(IReadOnlyList<TopologyNode> existing, int removeCount) =>
        existing.OrderByDescending(child => _snapshot.GetPosition(child.Id)).Take(removeCount).ToArray();

    private IReadOnlyList<TopologyNode> RemoveChildren(IReadOnlyList<TopologyNode> existing, int removeCount)
    {
        var targets = GetRemovalTargets(existing, removeCount);
        var removedNodes = new List<TopologyNode>(removeCount);
        try
        {
            foreach (var target in targets) removedNodes.AddRange(_snapshot.RemoveNode(target.Id));
            _channels.RemoveByNodes(removedNodes);
            PruneBindings();
            _busDevices.ReleaseOwners(PointOwnerKind.Physical, removedNodes.Select(node => node.Id));
            _controlGroups.PruneMissing();
            _temperatureZones.PruneMissing();
            _hasChanges = true;
            _hasTopologyChanges = true;
            return Array.AsReadOnly(removedNodes.ToArray());
        }
        catch { _isFaulted = true; throw; }
    }

    private void EnsureSessionEditable()
    {
        if (_isCommitted)
            throw new InvalidOperationException("当前编辑会话已提交结束，禁止再次修改或重复提交，请重新创建 TopologyEditor。");
        if (_isFaulted)
            throw new InvalidOperationException("当前编辑会话在批量修改中途发生异常并已失效，禁止继续修改或提交，请重新创建 TopologyEditor。");
    }
}
