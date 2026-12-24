using System.Collections.ObjectModel;
using System.ComponentModel;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

public sealed class TopologyNodeViewModel(
    TopologyNode node, Func<Guid, IReadOnlyList<TopologyNode>> readChildren,
    TopologyNodeViewModel? parent = null, TopologyProfile? profile = null,
    Func<Guid, int>? readChannelCount = null, Func<Guid, int>? readPointCount = null) : INotifyPropertyChanged
{
    private TopologyProfile Profile { get; } = parent?.Profile ?? profile ?? TopologyProfile.Full;
    private ObservableCollection<TopologyNodeViewModel>? _children;

    public Guid Id => node.Id;
    internal TopologyNodeViewModel? Parent => parent;
    public int ChannelCount => readChannelCount?.Invoke(Id) ?? 0;
    public int PointCount => readPointCount?.Invoke(Id) ?? 0;

    /// <summary>刷新已展开子树的通道和点位计数。</summary>
    internal void RefreshCounts()
    {
        PropertyChanged?.Invoke(this, new(nameof(ChannelCount)));
        PropertyChanged?.Invoke(this, new(nameof(PointCount)));
        foreach (var child in _children ?? []) child.RefreshCounts();
    }

    public string Name => node.Name;
    public NodeType Type => node.Type;
    public string? ParentPath => parent?.Path;
    public string Path => parent is null ? Name : $"{parent.Path} / {Name}";
    public string TypeName => Label(node.Type);
    public string? ChildTypeName => Profile.GetAllowedChildType(node.Type) is { } type ? Label(type) : null;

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
        new(child, readChildren, this, readChannelCount: readChannelCount, readPointCount: readPointCount);

    internal void RefreshChildren()
    {
        var current = readChildren(Id);
        // 增量同步子节点，保留既有展开状态。
        if (current.Count < Children.Count)
        {
            var retained = current.Select(child => child.Id).ToHashSet();
            for (var i = Children.Count - 1; i >= 0; i--)
            {
                if (!retained.Contains(Children[i].Id)) Children.RemoveAt(i);
            }
        }
        else
        {
            foreach (var child in current.Skip(Children.Count))
                Children.Add(CreateChild(child));
        }
        IsExpanded = current.Count > 0;
    }

    internal static string Label(NodeType type) => type switch
    {
        NodeType.Project => "项目",
        NodeType.Cabinet => "柜体",
        NodeType.Layer => "层",
        NodeType.Slot => "槽位",
        NodeType.Fixture => "治具",
        NodeType.ProductPosition => "产品位",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    public event PropertyChangedEventHandler? PropertyChanged;
}
