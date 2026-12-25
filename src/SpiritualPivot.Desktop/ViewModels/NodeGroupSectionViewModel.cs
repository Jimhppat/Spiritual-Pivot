using System.Collections.ObjectModel;
using System.ComponentModel;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>逻辑分区页的一段，控制组与温区共用。</summary>
public sealed class NodeGroupSectionViewModel : INotifyPropertyChanged
{
    private readonly TopologyPageViewModel _topology;
    private readonly NodeGroupKind _kind;
    private LogicalTree? _tree;

    /// <param name="noun">按钮上的简称，如“分组”。</param>
    public NodeGroupSectionViewModel(TopologyPageViewModel topology, NodeGroupKind kind, string noun)
    {
        _kind = kind;
        Label = NodeGroup.LabelOf(kind);
        CreateText = $"新建{noun}";
        DeleteText = $"删除{noun}";
        _topology = topology;
        if (kind == NodeGroupKind.TemperatureZone) Points = new ZonePointsViewModel(topology);
        // 保存期间整页禁用，保存按钮跟随拓扑页的可保存状态。
        topology.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TopologyPageViewModel.IsBusy) or nameof(TopologyPageViewModel.CanSave))
                Notify(e.PropertyName);
        };
    }

    /// <summary>分组用途的显示名称。</summary>
    public string Label { get; }
    public string CreateText { get; }
    public string DeleteText { get; }
    public string NameText => $"{Label}名称";
    public string EmptyText => $"暂无{Label}";

    /// <summary>温区可以绑定的点位，控制组没有。</summary>
    public ZonePointsViewModel? Points { get; }
    public bool CanBindPoints => Points is not null;
    public IReadOnlyList<string> Views { get; } = ["节点", "点位"];

    /// <summary>0 勾选节点，1 勾选点位。</summary>
    public int ViewIndex
    {
        get;
        set
        {
            if (field == value || value is not (0 or 1)) return;
            field = value;
            Notify(nameof(ViewIndex), nameof(ShowPoints));
        }
    }

    public bool ShowPoints => ViewIndex == 1;

    /// <summary>当前是否显示这一段。</summary>
    public bool IsActive
    {
        get;
        internal set
        {
            field = value;
            Notify(nameof(IsActive));
        }
    }

    public bool HasProject => _topology.HasProject;
    public bool IsBusy => _topology.IsBusy;
    public bool CanSave => _topology.CanSave;
    public ObservableCollection<NodeGroupItemViewModel> Groups { get; } = [];
    public bool HasGroups => Groups.Count > 0;
    public IReadOnlyList<NodeGroupNodeViewModel> Roots { get; private set; } = [];
    public bool HasSelectedGroup => SelectedGroup is not null;
    public bool IsBranch => SelectedGroup is { } group && _tree?.HasChildren(group.Id) == true;
    public IReadOnlyList<GroupParentChoice> Parents { get; private set; } = [];
    public GroupParentChoice? ParentChoice { get; set; }
    internal bool HasBoundPoints => SelectedGroup is { } group && Editor is { } editor &&
        editor.GetDevices().SelectMany(device => editor.GetPoints(device.Id)).Any(point =>
            _kind == NodeGroupKind.Control ? point.ControlGroupId == group.Id : point.ZoneId == group.Id);

    public NodeGroupItemViewModel? SelectedGroup
    {
        get;
        set
        {
            if (field == value) return;
            if (field?.Id != value?.Id) GroupName = value?.Name;
            field = value;
            UpdateMembership();
            Notify(nameof(SelectedGroup), nameof(HasSelectedGroup));
        }
    }

    public string? GroupName
    {
        get;
        set
        {
            field = value;
            Notify(nameof(GroupName));
        }
    }

    internal Membership CurrentMembership { get; private set; } = Membership.Empty;

    private TopologyEditor? Editor => _topology.Editor;

    /// <summary>按编辑会话重建节点树与分组列表。</summary>
    public void Reload()
    {
        Roots = Editor is { } editor
            ? [new NodeGroupNodeViewModel(this, editor.Root, parent: null) { IsExpanded = true }]
            : [];
        SyncGroups(SelectedGroup?.Id);
        Notify(nameof(HasProject), nameof(Roots), nameof(IsBusy), nameof(CanSave));
    }

    public void CreateGroup() => Edit(editor => editor.CreateGroup(_kind).Id);

    public void CreateChild()
    {
        if (SelectedGroup is { } group) Edit(editor => editor.CreateChildGroup(_kind, group.Id).Id);
    }

    public void MoveSelected()
    {
        if (SelectedGroup is not { } group || ParentChoice is not { } target) return;
        Edit(editor =>
        {
            editor.MoveGroup(_kind, group.Id, target.Id);
            return group.Id;
        });
    }

    public void RenameSelectedGroup()
    {
        if (SelectedGroup is not { } group) return;
        Edit(editor =>
        {
            editor.RenameGroup(_kind, group.Id, GroupName ?? string.Empty);
            return group.Id;
        });
        GroupName = group.Name;
    }

    public void DeleteSelectedGroup()
    {
        if (SelectedGroup is not { } group) return;
        Edit(editor =>
        {
            editor.DeleteGroup(_kind, group.Id);
            return null;
        });
    }

    /// <summary>
    /// 勾选把节点连同整棵子树加入当前组，取消勾选把节点移出。
    /// </summary>
    public void SetMembership(NodeGroupNodeViewModel node, bool include)
    {
        if (IsBranch || SelectedGroup is not { } group) return;
        Edit(editor =>
        {
            if (include) editor.AddToGroup(_kind, group.Id, [node.Id]);
            else editor.RemoveFromGroup(_kind, [node.Id]);
            return group.Id;
        });
    }

    internal IReadOnlyList<TopologyNode> ReadChildren(Guid nodeId) => Editor?.GetChildren(nodeId) ?? [];

    // 按会话实际状态刷新，保证界面一致。
    private void Edit(Func<TopologyEditor, Guid?> change)
    {
        if (Editor is not { } editor) return;
        var selectId = SelectedGroup?.Id;
        try
        {
            selectId = change(editor);
        }
        finally
        {
            _topology.NotifyEdited();
            SyncGroups(selectId);
        }
    }

    // 按标识就地同步分组列表，刷新时列表选中项不会跳动。
    private void SyncGroups(Guid? selectId)
    {
        _tree = Editor?.GetLogicalTree(_kind);
        var groups = _tree?.Ordered ?? [];
        var ids = groups.Select(item => item.Group.Id).ToHashSet();
        for (var i = Groups.Count - 1; i >= 0; i--)
        {
            if (!ids.Contains(Groups[i].Id)) Groups.RemoveAt(i);
        }

        var index = 0;
        foreach (var (group, depth) in groups)
        {
            var item = Groups.FirstOrDefault(item => item.Id == group.Id);
            if (item is null) Groups.Insert(index, item = new NodeGroupItemViewModel(group));
            else if (Groups[index] != item) Groups.Move(Groups.IndexOf(item), index);
            item.Update(_tree!.Resolve(group.Id), depth, _tree.HasChildren(group.Id));
            index++;
        }

        SelectedGroup = Groups.FirstOrDefault(item => item.Id == selectId) ?? Groups.FirstOrDefault();
        UpdateMembership();
        Points?.Reload(SelectedGroup?.Id);
        Notify(nameof(HasGroups));
    }

    private void UpdateMembership()
    {
        var groups = _tree?.Ordered ?? [];
        var selected = groups.FirstOrDefault(item => item.Group.Id == SelectedGroup?.Id).Group;
        var subtree = selected is null ? [] : _tree!.Subtree(selected.Id).Select(group => group.Id).ToHashSet();
        CurrentMembership = Membership.From(groups.Select(item => item.Group), selected?.Id, subtree);
        Parents = [new(null, "顶级"), .. groups.Where(item => !subtree.Contains(item.Group.Id) && item.Group.MemberIds.Count == 0)
            .Select(item => new GroupParentChoice(item.Group.Id, item.Group.Name))];
        Notify(nameof(Parents), nameof(IsBranch));
        ParentChoice = Parents.FirstOrDefault(item => item.Id == selected?.ParentId);
        Notify(nameof(ParentChoice));
        foreach (var root in Roots) root.Update();
        Points?.Select(SelectedGroup?.Id);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }

    /// <summary>
    /// 直接成员到所在分组的映射，以及当前选中的分组。
    /// </summary>
    internal sealed record Membership(IReadOnlyDictionary<Guid, NodeGroup> Owners, Guid? SelectedGroupId, HashSet<Guid> Subtree)
    {
        public static Membership Empty { get; } = new(new Dictionary<Guid, NodeGroup>(), null, []);

        public static Membership From(IEnumerable<NodeGroup> groups, Guid? selectedGroupId, HashSet<Guid> subtree)
        {
            var owners = new Dictionary<Guid, NodeGroup>();
            foreach (var group in groups)
            {
                foreach (var memberId in group.MemberIds)
                    owners[memberId] = group;
            }

            return new(owners, selectedGroupId, subtree);
        }
    }
}

public sealed record GroupParentChoice(Guid? Id, string Name)
{
    public override string ToString() => Name;
}

public sealed class NodeGroupItemViewModel : INotifyPropertyChanged
{
    internal NodeGroupItemViewModel(NodeGroup group)
    {
        Id = group.Id;
        Name = group.Name;
        MemberCount = group.MemberIds.Count;
    }

    public Guid Id { get; }
    public string Name { get; private set; }
    public string DisplayName { get; private set; } = "";

    /// <summary>
    /// 汇总末级分区绑定的物理节点数。
    /// </summary>
    public int MemberCount { get; private set; }

    internal void Update(NodeGroup group, int depth, bool branch)
    {
        Name = group.Name;
        DisplayName = new string('　', depth) + (branch ? "▾ " : "") + Name;
        MemberCount = group.MemberIds.Count;
        PropertyChanged?.Invoke(this, new(nameof(Name)));
        PropertyChanged?.Invoke(this, new(nameof(DisplayName)));
        PropertyChanged?.Invoke(this, new(nameof(MemberCount)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class NodeGroupNodeViewModel : INotifyPropertyChanged
{
    private readonly NodeGroupSectionViewModel _page;
    private readonly NodeGroupNodeViewModel? _parent;
    private ObservableCollection<NodeGroupNodeViewModel>? _children;

    internal NodeGroupNodeViewModel(NodeGroupSectionViewModel page, TopologyNode node, NodeGroupNodeViewModel? parent)
    {
        _page = page;
        _parent = parent;
        Id = node.Id;
        Name = node.Name;
        IsRoot = node.Type == NodeType.Project;
        Update();
    }

    public Guid Id { get; }
    public string Name { get; }
    public bool IsRoot { get; }
    public bool IsChecked { get; private set; }
    public bool CanToggle { get; private set; }

    /// <summary>直接归属其他分组时显示该组名。</summary>
    public string? GroupTag { get; private set; }

    public bool HasGroupTag => GroupTag is not null;

    public bool IsExpanded
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(IsExpanded));
        }
    }

    public ObservableCollection<NodeGroupNodeViewModel> Children =>
        _children ??= new(_page.ReadChildren(Id).Select(child => new NodeGroupNodeViewModel(_page, child, this)));

    // 随上级打包的节点锁定勾选，由上级调整。
    internal void Update()
    {
        var membership = _page.CurrentMembership;
        NodeGroup? owner = null;
        var inherited = false;
        for (var node = this; node is not null; node = node._parent)
        {
            if (!membership.Owners.TryGetValue(node.Id, out var group)) continue;
            owner = group;
            inherited = !ReferenceEquals(node, this);
            break;
        }

        IsChecked = owner is not null && membership.Subtree.Contains(owner.Id);
        CanToggle = !IsRoot && membership.SelectedGroupId is not null && !inherited && !_page.IsBranch;
        GroupTag = owner is not null && !inherited && owner.Id != membership.SelectedGroupId ? owner.Name : null;
        Notify(nameof(IsChecked), nameof(CanToggle), nameof(GroupTag), nameof(HasGroupTag));

        if (_children is null) return;
        foreach (var child in _children) child.Update();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }
}
