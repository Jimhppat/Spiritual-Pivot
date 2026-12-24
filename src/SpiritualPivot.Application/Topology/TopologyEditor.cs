using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>项目拓扑、控制组、通道与总线编辑会话。</summary>
public sealed class TopologyEditor
{
    private readonly ITopologyProject _project;
    private readonly TopologyTree _snapshot;
    private readonly ControlGroupDraft _controlGroups;
    private readonly ChannelDraft _channels;
    private readonly BusDeviceDraft _busDevices;
    private readonly PointBindingDraft _bindings;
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
        _controlGroups = new ControlGroupDraft(_snapshot, project.GetControlGroups());
        _channels = new ChannelDraft(_snapshot, project.GetChannels());
        _busDevices = new BusDeviceDraft(project.GetBuses(), project.GetDevices(), project.GetPoints());
        _bindings = new PointBindingDraft(project.GetBindings(), _channels.GetAll(), _busDevices.Points);
    }

    public TopologyNode Root => _snapshot.Root;
    public TopologyProfile Profile => _snapshot.Profile;
    public BarcodeDefaultProfile BarcodeDefaults => _barcodeDefaults;
    public IReadOnlyList<ControlGroup> ControlGroups => _controlGroups.Groups;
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
                channelCount += _channels.GetCount(node.Id);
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

    public ControlGroup CreateControlGroup(string? name = null) => Edit(() => _controlGroups.Create(name));
    public void RenameControlGroup(Guid groupId, string name) => EditIfChanged(() => _controlGroups.Rename(groupId, name));
    public void DeleteControlGroup(Guid groupId) => Edit(() => _controlGroups.Delete(groupId));
    public int AddToControlGroup(Guid groupId, IEnumerable<Guid> nodeIds)
    {
        EnsureSessionEditable();
        ArgumentNullException.ThrowIfNull(nodeIds);
        var count = _controlGroups.AddNodes(groupId, nodeIds);
        if (count > 0) _hasChanges = true;
        return count;
    }

    public int RemoveFromControlGroup(IEnumerable<Guid> nodeIds)
    {
        EnsureSessionEditable();
        ArgumentNullException.ThrowIfNull(nodeIds);
        var count = _controlGroups.RemoveNodes(nodeIds);
        if (count > 0) _hasChanges = true;
        return count;
    }

    public ControlGroup? FindControlGroup(Guid nodeId) => _controlGroups.FindByNode(nodeId);
    public IReadOnlyList<TopologyNode> GetControlGroupNodes(Guid groupId) => _controlGroups.GetNodes(groupId);

    public IReadOnlyList<ChannelTwin> GetChannels(Guid nodeId) => _channels.GetByNode(nodeId);
    public int GetChannelCount(Guid nodeId) => _channels.GetCount(nodeId);
    public IReadOnlyList<TopologyNode> GetProductPositionsWithoutChannel(Guid scopeNodeId) =>
        _channels.GetProductPositionsWithoutChannel(scopeNodeId);
    public ChannelTwin CreateChannel(Guid nodeId, string? name = null) => Edit(() => _channels.Create(nodeId, name));
    public void RenameChannel(Guid nodeId, Guid channelId, string name) =>
        EditIfChanged(() => _channels.Rename(nodeId, channelId, name));
    public void DeleteChannel(Guid nodeId, Guid channelId) => EditAndPrune(() => _channels.Delete(nodeId, channelId));

    public IReadOnlyList<BusDefinition> GetBuses() => _busDevices.Buses;
    public BusDefinition CreateBus(string name, BusEndpoint endpoint, BusTimeouts? timeouts = null) =>
        Edit(() => _busDevices.CreateBus(name, endpoint, timeouts));
    public void RenameBus(Guid id, string name) => EditIfChanged(() => _busDevices.RenameBus(id, name));
    public void UpdateBus(BusDefinition bus) => EditIfChanged(() => _busDevices.UpdateBus(bus));
    public void DeleteBus(Guid id) => EditAndPrune(() => _busDevices.DeleteBus(id));

    public IReadOnlyList<DeviceDefinition> GetDevices() => _busDevices.Devices;
    public IReadOnlyList<DeviceDefinition> CreateDevices(
        Guid busId, DeviceModel model, string name, int station = 1, int count = 1) =>
        Edit(() => _busDevices.CreateDevices(busId, model, name, station, count));
    public void UpdateDevice(DeviceDefinition device) => EditIfChanged(() => _busDevices.UpdateDevice(device));
    public void DeleteDevice(Guid id) => EditAndPrune(() => _busDevices.DeleteDevice(id));

    public IReadOnlyList<PlcPoint> GetPoints(Guid deviceId) => _busDevices.GetPoints(deviceId);
    public void AddPoint(PlcPoint point, PlcPoint? before = null) => EditIfChanged(() => _busDevices.AddPoint(point, before));
    /// <summary>已绑定的点位改编号时绑定跟着走，会使绑定失效的改动被拒绝。</summary>
    public void UpdatePoint(PlcPoint current, PlcPoint next) => EditIfChanged(() =>
    {
        var binding = _bindings.Find(current);
        if (binding?.Misfit(next) is { } reason)
            throw new InvalidOperationException($"点位 {current.Address} 已绑定到“{OwnerOf(binding)}”，{reason}请先修改绑定。");
        if (!_busDevices.UpdatePoint(current, next)) return false;
        if (binding is not null) _bindings.Replace(binding, binding with { Area = next.Area, Number = next.Number });
        return true;
    });
    public void DeletePoints(Guid deviceId, IReadOnlyCollection<PlcPoint> points) =>
        EditIfChanged(() => _busDevices.DeletePoints(deviceId, points) && PruneBindings());
    /// <summary>整表替换一台 PLC 的点表，失效的绑定一并移除。</summary>
    public void ReplacePoints(Guid deviceId, IReadOnlyList<PlcPoint> points) =>
        EditIfChanged(() => _busDevices.ReplacePoints(deviceId, points) && PruneBindings());

    /// <summary>节点绑定的全部点位，跨通道按写入顺序排列。</summary>
    public IReadOnlyList<PointBinding> GetNodeBindings(Guid nodeId) => _bindings.GetByChannels(ChannelIdsOf(nodeId));
    public IReadOnlyList<PointBinding> GetBindings(Guid channelId) => _bindings.GetByChannels(new HashSet<Guid> { channelId });
    public bool IsBound(PlcPoint point) => _bindings.Find(point) is not null;

    /// <summary>点位表换成这些点位后会失效的绑定数量。</summary>
    public int CountLostBindings(Guid deviceId, IReadOnlyList<PlcPoint> points) => _bindings.GetAll().Count(binding =>
        binding.DeviceId == deviceId && (points.FirstOrDefault(binding.Uses) is not { } point || binding.Misfit(point) is not null));

    /// <summary>给节点绑定点位，没有指定通道时新建一个。</summary>
    public PointBinding AddBinding(Guid nodeId, Guid? channelId, PlcPoint point, string? onStart, string? onStop) => Edit(() =>
    {
        // 先校验再建通道，失败时不留下空通道。
        var binding = PointBinding.Create(channelId ?? Guid.Empty, point, onStart, onStop);
        CheckFree(point, null);
        if (channelId is null) binding = binding with { ChannelId = _channels.Create(nodeId, null).Id };
        _bindings.Add(binding);
        return binding;
    });

    public PointBinding UpdateBinding(PointBinding current, Guid channelId, PlcPoint point, string? onStart, string? onStop)
    {
        var next = PointBinding.Create(channelId, point, onStart, onStop);
        CheckFree(point, current);
        EditIfChanged(() => _bindings.Replace(current, next));
        return next;
    }

    /// <summary>在同一节点内调整写入顺序。</summary>
    public void MoveBinding(PointBinding binding, bool up) =>
        EditIfChanged(() => _bindings.Move(binding, ChannelIdsOf(ChannelOf(binding).NodeId), up));
    public void DeleteBinding(PointBinding binding) => Edit(() => _bindings.Delete(binding));

    public void Save()
    {
        EnsureSessionEditable();
        if (_hasChanges)
        {
            _project.Save(_snapshot, _barcodeDefaults, _controlGroups.Groups,
                _channels.GetAll(), _busDevices.Buses, _busDevices.Devices, _busDevices.Points, _bindings.GetAll());
        }

        _isCommitted = true;
    }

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

    private void EditAndPrune(Action action) => Edit(() => { action(); PruneBindings(); });

    private bool PruneBindings()
    {
        _bindings.Prune(_channels.GetAll(), _busDevices.Points);
        return true;
    }

    private void CheckFree(PlcPoint point, PointBinding? self)
    {
        if (!_busDevices.Points.Contains(point)) throw new KeyNotFoundException($"未找到点位 {point.Address}。");
        if (_bindings.Find(point) is { } other && other != self)
            throw new InvalidOperationException($"点位 {point.Address} 已绑定到“{OwnerOf(other)}”，不能重复绑定。");
    }

    private HashSet<Guid> ChannelIdsOf(Guid nodeId) => _channels.GetByNode(nodeId).Select(channel => channel.Id).ToHashSet();
    private ChannelTwin ChannelOf(PointBinding binding) => _channels.GetAll().First(item => item.Id == binding.ChannelId);

    private string OwnerOf(PointBinding binding)
    {
        var channel = ChannelOf(binding);
        return $"{_snapshot.GetNode(channel.NodeId).Name} / {channel.Name}";
    }

    private void EditIfChanged(Func<bool> action)
    {
        EnsureSessionEditable();
        if (action()) _hasChanges = true;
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
            _controlGroups.PruneMissing();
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
