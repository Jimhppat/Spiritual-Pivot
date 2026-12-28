using System.Collections.ObjectModel;
using System.ComponentModel;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>可以放在节点下面的一种下级。</summary>
public sealed record ChildKind(NodeType Type)
{
    public override string ToString() => NodeTypes.LabelOf(Type);
}

public sealed class TopologyNodeViewModel(
    TopologyNode node, Func<Guid, IReadOnlyList<TopologyNode>> readChildren,
    TopologyNodeViewModel? parent = null, TopologyProfile? profile = null,
    Func<Guid, int>? readChannelCount = null) : INotifyPropertyChanged
{
    private TopologyProfile Profile { get; } = parent?.Profile ?? profile ?? TopologyProfile.Full;
    private ObservableCollection<TopologyNodeViewModel>? _children;
    private ChildKind? _childKind;

    public Guid Id => node.Id;
    internal TopologyNodeViewModel? Parent => parent;
    public int ChannelCount => readChannelCount?.Invoke(Id) ?? 0;

    /// <summary>刷新已展开子树的通道计数。</summary>
    internal void RefreshCounts()
    {
        PropertyChanged?.Invoke(this, new(nameof(ChannelCount)));
        foreach (var child in _children ?? []) child.RefreshCounts();
    }

    public string Name => node.Name;
    public NodeType Type => node.Type;
    public string Path => parent is null ? Name : $"{parent.Path} / {Name}";
    public string TypeName => NodeTypes.LabelOf(node.Type);

    public IReadOnlyList<ChildKind> ChildKinds => [.. Profile.GetAllowedChildTypes(node.Type).Select(type => new ChildKind(type))];
    public bool HasChildKinds => ChildKinds.Count > 1;
    public bool CanChangeChildKind => Children.Count == 0;
    public string? ChildTypeName => ChildKind?.ToString();

    /// <summary>已有下级时取实际类型，没有时可以选择。</summary>
    public ChildKind? ChildKind
    {
        get => Children.Count > 0 ? new ChildKind(Children[0].Type) : _childKind ?? ChildKinds.FirstOrDefault();
        set
        {
            if (value is null || value == ChildKind || !CanChangeChildKind) return;
            _childKind = value;
            NotifyChildKind();
        }
    }

    public bool IsExpanded
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
        }
    }

    public ObservableCollection<TopologyNodeViewModel> Children =>
        _children ??= new(readChildren(Id).Select(CreateChild));

    private TopologyNodeViewModel CreateChild(TopologyNode child) =>
        new(child, readChildren, this, readChannelCount: readChannelCount);

    internal void RefreshChildren()
    {
        SyncChildren();
        IsExpanded = Children.Count > 0;
    }

    /// <summary>同步整棵子树，未展开过的节点不读取。</summary>
    internal void RefreshSubtree()
    {
        if (_children is null) return;
        SyncChildren();
        foreach (var child in Children) child.RefreshSubtree();
    }

    // 按标识增量同步，保留既有展开状态。
    private void SyncChildren()
    {
        var current = readChildren(Id);
        var retained = current.Select(child => child.Id).ToHashSet();
        for (var i = Children.Count - 1; i >= 0; i--)
        {
            if (!retained.Contains(Children[i].Id)) Children.RemoveAt(i);
        }

        for (var i = 0; i < current.Count; i++)
        {
            if (i >= Children.Count || Children[i].Id != current[i].Id) Children.Insert(i, CreateChild(current[i]));
        }

        NotifyChildKind();
    }

    private void NotifyChildKind()
    {
        foreach (var name in (string[])[nameof(ChildKind), nameof(ChildTypeName), nameof(CanChangeChildKind)])
            PropertyChanged?.Invoke(this, new(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
