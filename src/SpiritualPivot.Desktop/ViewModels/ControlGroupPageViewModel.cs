using System.Collections.ObjectModel;
using System.ComponentModel;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>
/// 控制分组页：左侧列出控制组，右侧节点树勾选当前组成员。
/// 与拓扑页共用同一编辑会话，修改随“保存项目”一起提交；分组规则见 ControlGroup 与 TopologyEditor。
/// </summary>
public sealed class ControlGroupPageViewModel : INotifyPropertyChanged
{
    private readonly TopologyPageViewModel _topology;

    public ControlGroupPageViewModel(TopologyPageViewModel topology)
    {
        _topology = topology;
        // 保存期间整页禁用，保存按钮跟随拓扑页的可保存状态。
        topology.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TopologyPageViewModel.IsBusy) or nameof(TopologyPageViewModel.CanSave))
                Notify(e.PropertyName);
        };
    }

    public bool HasProject => _topology.HasProject;
    public bool IsBusy => _topology.IsBusy;
    public bool CanSave => _topology.CanSave;
    public ObservableCollection<ControlGroupItemViewModel> Groups { get; } = [];
    public bool HasGroups => Groups.Count > 0;
    public IReadOnlyList<ControlGroupNodeViewModel> Roots { get; private set; } = [];
    public bool HasSelectedGroup => SelectedGroup is not null;

    public ControlGroupItemViewModel? SelectedGroup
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

    /// <summary>
    /// 进入页面或保存后重新读取编辑会话：重建节点树与分组列表，保留当前选中的控制组。
    /// </summary>
    public void Reload()
    {
        Roots = Editor is { } editor
            ? [new ControlGroupNodeViewModel(this, editor.Root, parent: null) { IsExpanded = true }]
            : [];
        SyncGroups(SelectedGroup?.Id);
        Notify(nameof(HasProject), nameof(Roots), nameof(IsBusy), nameof(CanSave));
    }

    public void CreateGroup() => Edit(editor => editor.CreateControlGroup().Id);

    public void RenameSelectedGroup()
    {
        if (SelectedGroup is not { } group) return;
        Edit(editor =>
        {
            editor.RenameControlGroup(group.Id, GroupName ?? string.Empty);
            return group.Id;
        });
        GroupName = group.Name;
    }

    public void DeleteSelectedGroup()
    {
        if (SelectedGroup is not { } group) return;
        Edit(editor =>
        {
            editor.DeleteControlGroup(group.Id);
            return null;
        });
    }

    /// <summary>
    /// 勾选把节点连同整棵子树加入当前组，取消勾选把节点移出。
    /// </summary>
    public void SetMembership(ControlGroupNodeViewModel node, bool include)
    {
        if (SelectedGroup is not { } group) return;
        Edit(editor =>
        {
            if (include) editor.AddToControlGroup(group.Id, [node.Id]);
            else editor.RemoveFromControlGroup([node.Id]);
            return group.Id;
        });
    }

    internal IReadOnlyList<TopologyNode> ReadChildren(Guid nodeId) => Editor?.GetChildren(nodeId) ?? [];

    // 无论修改是否成功都按编辑会话刷新，界面始终显示会话中的实际分组。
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
        var groups = Editor?.ControlGroups ?? [];
        for (var i = Groups.Count - 1; i >= 0; i--)
        {
            if (!groups.Any(group => group.Id == Groups[i].Id)) Groups.RemoveAt(i);
        }

        foreach (var group in groups)
        {
            if (Groups.FirstOrDefault(item => item.Id == group.Id) is { } item) item.Update(group);
            else Groups.Add(new ControlGroupItemViewModel(group));
        }

        SelectedGroup = Groups.FirstOrDefault(item => item.Id == selectId) ?? Groups.FirstOrDefault();
        UpdateMembership();
        Notify(nameof(HasGroups));
    }

    private void UpdateMembership()
    {
        CurrentMembership = Membership.From(Editor?.ControlGroups ?? [], SelectedGroup?.Id);
        foreach (var root in Roots) root.Update();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }

    /// <summary>
    /// 直接成员到所在控制组的映射，以及当前选中的控制组。
    /// </summary>
    internal sealed record Membership(IReadOnlyDictionary<Guid, ControlGroup> Owners, Guid? SelectedGroupId)
    {
        public static Membership Empty { get; } = new(new Dictionary<Guid, ControlGroup>(), null);

        public static Membership From(IReadOnlyList<ControlGroup> groups, Guid? selectedGroupId)
        {
            var owners = new Dictionary<Guid, ControlGroup>();
            foreach (var group in groups)
            {
                foreach (var memberId in group.MemberIds)
                    owners[memberId] = group;
            }

            return new(owners, selectedGroupId);
        }
    }
}

public sealed class ControlGroupItemViewModel : INotifyPropertyChanged
{
    internal ControlGroupItemViewModel(ControlGroup group)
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

    internal void Update(ControlGroup group)
    {
        Name = group.Name;
        MemberCount = group.MemberIds.Count;
        PropertyChanged?.Invoke(this, new(nameof(Name)));
        PropertyChanged?.Invoke(this, new(nameof(MemberCount)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class ControlGroupNodeViewModel : INotifyPropertyChanged
{
    private readonly ControlGroupPageViewModel _page;
    private readonly ControlGroupNodeViewModel? _parent;
    private ObservableCollection<ControlGroupNodeViewModel>? _children;

    internal ControlGroupNodeViewModel(ControlGroupPageViewModel page, TopologyNode node, ControlGroupNodeViewModel? parent)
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

    /// <summary>
    /// 直接加入其他控制组时显示该组名称；随上级打包的节点不重复标注。
    /// </summary>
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

    public ObservableCollection<ControlGroupNodeViewModel> Children =>
        _children ??= new(_page.ReadChildren(Id).Select(child => new ControlGroupNodeViewModel(_page, child, this)));

    // 节点本身或某个上级是组成员时属于该组；随上级打包的节点锁定勾选，只能通过上级调整。
    internal void Update()
    {
        var membership = _page.CurrentMembership;
        ControlGroup? owner = null;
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
