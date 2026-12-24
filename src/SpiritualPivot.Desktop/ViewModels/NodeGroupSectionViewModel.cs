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
        if (SelectedGroup is not { } group) return;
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
        var groups = Editor?.GetGroups(_kind) ?? [];
        for (var i = Groups.Count - 1; i >= 0; i--)
        {
            if (!groups.Any(group => group.Id == Groups[i].Id)) Groups.RemoveAt(i);
        }

        foreach (var group in groups)
        {
            if (Groups.FirstOrDefault(item => item.Id == group.Id) is { } item) item.Update(group);
            else Groups.Add(new NodeGroupItemViewModel(group));
        }

        SelectedGroup = Groups.FirstOrDefault(item => item.Id == selectId) ?? Groups.FirstOrDefault();
        UpdateMembership();
        Points?.Reload(SelectedGroup?.Id);
        Notify(nameof(HasGroups));
    }

    private void UpdateMembership()
    {
        CurrentMembership = Membership.From(Editor?.GetGroups(_kind) ?? [], SelectedGroup?.Id);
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
    internal sealed record Membership(IReadOnlyDictionary<Guid, NodeGroup> Owners, Guid? SelectedGroupId)
    {
        public static Membership Empty { get; } = new(new Dictionary<Guid, NodeGroup>(), null);

        public static Membership From(IReadOnlyList<NodeGroup> groups, Guid? selectedGroupId)
        {
            var owners = new Dictionary<Guid, NodeGroup>();
            foreach (var group in groups)
            {
                foreach (var memberId in group.MemberIds)
                    owners[memberId] = group;
            }

            return new(owners, selectedGroupId);
        }
    }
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

    /// <summary>
    /// 直接加入的节点数，不含随之打包的下级。
    /// </summary>
    public int MemberCount { get; private set; }

    internal void Update(NodeGroup group)
    {
        Name = group.Name;
        MemberCount = group.MemberIds.Count;
        PropertyChanged?.Invoke(this, new(nameof(Name)));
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

        IsChecked = owner is not null && owner.Id == membership.SelectedGroupId;
        CanToggle = !IsRoot && membership.SelectedGroupId is not null && !inherited;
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
