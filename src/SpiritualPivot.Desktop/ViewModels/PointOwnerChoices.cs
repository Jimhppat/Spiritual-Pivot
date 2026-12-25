using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

internal sealed record OwnerLevel(PointOwnerKind? Kind, NodeType? Type = null)
{
    public override string ToString() => Type is { } type ? $"物理层 · {TopologyNodeViewModel.Label(type)}"
        : Kind is { } kind ? PointOwnerChoices.Label(kind) : "未绑定";
}

internal sealed record OwnerChoice(PointOwner Owner, string Path)
{
    public override string ToString() => Path;
}

internal sealed record SignalChoice(PointRole Role)
{
    public override string ToString() => PointBindings.Label(Role);
}

/// <summary>按物理路径或逻辑路径区分所属对象。</summary>
internal sealed class PointOwnerChoices(TopologyEditor editor)
{
    private readonly LogicalTree _controls = editor.GetLogicalTree(NodeGroupKind.Control);
    private readonly LogicalTree _zones = editor.GetLogicalTree(NodeGroupKind.TemperatureZone);

    public static string Label(PointOwnerKind kind) => kind switch
    {
        PointOwnerKind.Physical => "物理层",
        PointOwnerKind.Control => "逻辑层 · 控制组",
        PointOwnerKind.TemperatureZone => "逻辑层 · 温区",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public string Describe(PointOwner? owner) => owner is null ? "未绑定" : $"{Label(owner.Kind)} / {PathOf(owner)}";

    public OwnerLevel[] Levels { get; } = [new(null),
        .. editor.Profile.EnabledLevels.Select(level => new OwnerLevel(PointOwnerKind.Physical, level)),
        new(PointOwnerKind.Control), new(PointOwnerKind.TemperatureZone)];

    public OwnerLevel LevelOf(PointOwner? owner) => new(owner?.Kind,
        owner?.Kind == PointOwnerKind.Physical ? editor.GetNode(owner.Id).Type : null);

    public IEnumerable<OwnerChoice> For(OwnerLevel level)
    {
        if (level.Kind is not { } kind) yield break;
        var ids = kind == PointOwnerKind.Physical
            ? editor.EnumerateNodes(editor.Root.Id).Where(node => node.Type == level.Type).Select(node => node.Id)
            : (kind == PointOwnerKind.Control ? _controls : _zones).Ordered.Select(item => item.Group.Id);
        foreach (var id in ids)
        {
            var owner = new PointOwner(kind, id);
            yield return new(owner, PathOf(owner));
        }
    }

    private string PathOf(PointOwner owner)
    {
        if (owner.Kind == PointOwnerKind.Control) return _controls.PathOf(owner.Id);
        if (owner.Kind == PointOwnerKind.TemperatureZone) return _zones.PathOf(owner.Id);
        var names = new Stack<string>();
        for (var node = editor.GetNode(owner.Id); node.ParentId is Guid parent; node = editor.GetNode(parent))
            names.Push(node.Name);
        return string.Join(" / ", names);
    }
}
