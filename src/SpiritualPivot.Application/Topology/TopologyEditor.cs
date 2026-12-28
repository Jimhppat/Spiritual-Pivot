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
    private readonly ChannelBindingDraft _bindings;
    private readonly NodeStructureDraft _structure;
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
        _bindings = new ChannelBindingDraft(_channels, _busDevices, project.GetChannelBindings());
        _structure = new NodeStructureDraft(_snapshot, _channels, _bindings, _busDevices, _controlGroups, _temperatureZones);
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

        var targets = _structure.GetTrailing(parentId, children.Count - targetCount);
        var impact = _structure.Measure(targets);
        channelCount = impact.Channels;
        releasedPointCount = impact.Points;
        return (targets, impact.Nodes - targets.Length);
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

    /// <param name="childType">下级类型，不填时沿用已有的或首选的。</param>
    public IReadOnlyList<TopologyNode> SetChildCount(Guid parentId, int targetCount, NodeType? childType = null)
    {
        EnsureSessionEditable();
        if (targetCount < 0 || targetCount > TopologyTree.MaxChildrenPerNode)
            throw new ArgumentOutOfRangeException(
                nameof(targetCount), targetCount, $"目标子节点数量必须在 0..{TopologyTree.MaxChildrenPerNode} 范围内。");

        var parent = _snapshot.GetNode(parentId);
        var currentChildren = _snapshot.GetChildren(parentId);
        var type = childType ?? (currentChildren.Count > 0 ? currentChildren[0].Type : Profile.GetAllowedChildType(parent.Type))
            ?? throw new InvalidOperationException($"节点类型 {parent.Type} 为最低层级，不允许作为可调整子节点的父节点。");
        if (!Profile.CanHaveChildType(parent.Type, type))
            throw new ArgumentException($"{NodeTypes.LabelOf(parent.Type)}下面不能放{NodeTypes.LabelOf(type)}。", nameof(childType));
        if (currentChildren.Count > 0 && currentChildren[0].Type != type)
            throw new InvalidOperationException("已有下级时不能更换类型，请先把数量改为 0。");

        if (targetCount == currentChildren.Count) return Array.Empty<TopologyNode>();
        return EditStructure(() =>
        {
            if (targetCount < currentChildren.Count)
                return _structure.Remove(_structure.GetTrailing(parentId, currentChildren.Count - targetCount));
            _structure.Add(parentId, type, targetCount - currentChildren.Count, _barcodeDefaults.Get(type));
            return Array.Empty<TopologyNode>();
        });
    }

    /// <summary>范围内直接放治具或产品位的节点，单层项目为空。</summary>
    public IReadOnlyList<TopologyNode> GetFixtureHolders(Guid scopeNodeId) => !Profile.AllowNestedFixtures ? []
        : [.. _snapshot.EnumerateDepthFirst(scopeNodeId).Where(node => node.Type == Profile.FixtureHolder)];

    /// <summary>重建范围内的治具前，统计会移除多少内容。</summary>
    public RemovalImpact PreviewFixtureRebuild(Guid scopeNodeId) =>
        _structure.Measure(GetFixtureHolders(scopeNodeId).SelectMany(holder => _snapshot.GetChildren(holder.Id)));

    /// <summary>清空范围内的治具和产品位，再按方案生成。</summary>
    public void RebuildFixtures(Guid scopeNodeId, RegularTopologyPlan plan)
    {
        EnsureSessionEditable();
        ArgumentNullException.ThrowIfNull(plan);
        var holders = GetFixtureHolders(scopeNodeId);
        if (holders.Count == 0) throw new InvalidOperationException("所选范围内没有可以设置治具的节点。");
        if (plan.Profile != Profile || !Profile.CanHaveChildType(Profile.FixtureHolder, plan.Levels[0]))
            throw new InvalidOperationException("治具方案与项目启用的层级不一致。");
        if (!plan.FitsInMemory) throw new InvalidOperationException("预计节点数超出当前可用内存，请减少数量。");

        EditStructure(() =>
        {
            var removed = _structure.Remove(holders.SelectMany(holder => _snapshot.GetChildren(holder.Id)));
            foreach (var holder in holders) plan.Populate(_snapshot, holder.Id, _barcodeDefaults);
            return removed;
        });
    }

    /// <summary>项目用到的层级，还没有节点时列出全部。</summary>
    public IReadOnlyList<NodeType> GetUsedLevels()
    {
        if (!Profile.AllowNestedFixtures || _snapshot.NodeCount == 1) return [.. Profile.EnabledLevels];
        var used = _snapshot.Nodes.Select(static node => node.Type).ToHashSet();
        return [.. Profile.EnabledLevels.Where(type => type.FixtureLevel() == 0 || used.Contains(type))];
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
        _bindings.Prune();
    });

    /// <summary>修改通道的功能，模块做不了的映射一起解除。</summary>
    public void SetChannelFunctions(IReadOnlyDictionary<Guid, ChannelFunction> functions, Func<DeviceDefinition, DeviceModel> modelOf) =>
        EditIfChanged(() =>
        {
            var unsuitable = _bindings.FindUnsuitable(functions, modelOf);
            if (!_channels.SetFunctions(functions)) return false;
            _bindings.Remove(unsuitable.Select(item => item.ChannelId));
            return true;
        });

    /// <summary>修改功能前，预览会解除的映射。</summary>
    public IReadOnlyList<ChannelBinding> PreviewFunctionChange(
        IReadOnlyDictionary<Guid, ChannelFunction> functions, Func<DeviceDefinition, DeviceModel> modelOf) =>
        _bindings.FindUnsuitable(functions, modelOf);

    /// <summary>全部通道映射，按模块和路号排列。</summary>
    public IReadOnlyList<ChannelBinding> GetChannelBindings() => _bindings.Items;

    /// <summary>一次映射一个或多个通道，有冲突时全部不改。</summary>
    public void SetChannelBindings(IReadOnlyCollection<ChannelBinding> bindings) => EditIfChanged(() => _bindings.Set(bindings));

    public void ClearChannelBinding(Guid channelId) => EditIfChanged(() => _bindings.Remove([channelId]));

    public IReadOnlyList<BusDefinition> GetBuses() => _busDevices.Buses;
    public BusDefinition CreateBus(string name, BusEndpoint endpoint, BusTimeouts? timeouts = null) =>
        Edit(() => _busDevices.CreateBus(name, endpoint, timeouts));
    public void RenameBus(Guid id, string name) => EditIfChanged(() => _busDevices.RenameBus(id, name));
    public void UpdateBus(BusDefinition bus) => EditIfChanged(() => _busDevices.UpdateBus(bus));
    public void DeleteBus(Guid id) => Edit(() =>
    {
        _busDevices.DeleteBus(id);
        _bindings.Prune();
    });

    public IReadOnlyList<DeviceDefinition> GetDevices() => _busDevices.Devices;
    public IReadOnlyList<DeviceDefinition> CreateDevices(
        Guid busId, DeviceModel model, string name, int station = 1, int count = 1) =>
        Edit(() => _busDevices.CreateDevices(busId, model, name, station, count));
    /// <param name="next">换型号时填新型号，满足不了已有映射时拒绝。</param>
    public void UpdateDevice(DeviceDefinition device, DeviceModel? next = null) => EditIfChanged(() =>
    {
        if (next is not null) _bindings.EnsureFits(device.Id, next);
        return _busDevices.UpdateDevice(device);
    });
    public void DeleteDevice(Guid id) => Edit(() =>
    {
        _busDevices.DeleteDevice(id);
        _bindings.Prune();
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
                _channels.GetAll(), _busDevices.Buses, _busDevices.Devices, _busDevices.Points, _bindings.Items);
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

    private T EditStructure<T>(Func<T> action)
    {
        try
        {
            var result = action();
            _hasChanges = true;
            _hasTopologyChanges = true;
            return result;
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
