using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>点击功能库时的默认插入位置。</summary>
public enum InsertPlacement { AfterSelected, BeforeSelected, AtStart, AtEnd }

/// <summary>流程中一个精确的插入或移动槽位。</summary>
public readonly record struct FlowSlot(IItemContainer Container, int Index);

/// <summary>拖拽悬停在流程节点上的落点区域。</summary>
public enum DropZone { None, Before, Inside, After, AfterLoop }

/// <summary>解析后的流程拖拽落点。</summary>
public readonly record struct FlowDropTarget(FlowSlot Slot, StepRow? Row, DropZone Zone);

/// <summary>流程位置解析、跨容器移动与拖拽落点计算。</summary>
public static class FlowPlanOps
{
    private static readonly HashSet<string> EmptyRunning = new(StringComparer.Ordinal);

    public static int IndexOf(ItemEdit item) => item.Parent.Items.IndexOf(item);

    /// <summary>判断某项是否为目标容器本身或其外层循环。</summary>
    public static bool Contains(ItemEdit ancestor, IItemContainer container)
    {
        for (var current = container; current is LoopEdit loop; current = loop.Parent)
            if (ReferenceEquals(loop, ancestor)) return true;
        return false;
    }

    /// <summary>按当前选中项和插入模式计算槽位。</summary>
    public static FlowSlot ResolveInsertSlot(PlanEdit plan, IReadOnlyList<ItemEdit> marked, InsertPlacement placement) =>
        placement switch
        {
            InsertPlacement.AtStart => new(plan, 0),
            InsertPlacement.AtEnd => new(plan, plan.Items.Count),
            InsertPlacement.BeforeSelected => marked is [var first, ..] ? new(first.Parent, IndexOf(first)) : new(plan, 0),
            _ => marked is [.., var last] ? new(last.Parent, IndexOf(last) + 1) : new(plan, plan.Items.Count)
        };

    /// <summary>判断连续选中项能否移动到目标槽位。</summary>
    public static bool CanMoveTo(IReadOnlyList<ItemEdit> items, FlowSlot target)
    {
        if (items.Count == 0 || target.Index < 0 || target.Index > target.Container.Items.Count) return false;
        var source = items[0].Parent;
        var sourceIndex = IndexOf(items[0]);
        if (sourceIndex < 0 || !AreContiguous(items, source, sourceIndex)) return false;
        if (ReferenceEquals(source, target.Container) && target.Index >= sourceIndex && target.Index <= sourceIndex + items.Count)
            return false;
        return !items.Any(item => Contains(item, target.Container));
    }

    /// <summary>把连续项移至目标槽位，并清理移空的原循环。</summary>
    public static void MoveTo(PlanEdit plan, IReadOnlyList<ItemEdit> items, FlowSlot target)
    {
        var source = items[0].Parent;
        var sourceIndex = IndexOf(items[0]);
        var adjusted = ReferenceEquals(source, target.Container) && target.Index > sourceIndex
            ? target.Index - items.Count : target.Index;

        PlanEdit.Take(items);
        PlanEdit.Insert(target.Container, adjusted, items);
        RemoveEmptyLoops(source);
        _ = plan;
    }

    /// <summary>查询目标槽位处尚未闭合的成对功能码集合。</summary>
    public static IReadOnlySet<string> RunningAt(FlowSlot slot, IReadOnlyDictionary<ItemEdit, PlanMoment> moments, IReadOnlySet<string> fallback)
    {
        if (slot.Index > 0)
            return moments.TryGetValue(slot.Container.Items[slot.Index - 1], out var after) ? after.After : fallback;
        if (slot.Container is LoopEdit loop)
            return moments.TryGetValue(loop, out var before) ? before.Before : fallback;
        return EmptyRunning;
    }

    /// <summary>删除连续项并清理变空的循环，返回应选中的邻近项。</summary>
    public static IEnumerable<ItemEdit> Delete(IReadOnlyList<ItemEdit> items)
    {
        var (parent, index) = (items[0].Parent, IndexOf(items[0]));
        PlanEdit.Take(items);
        while (parent is LoopEdit { Items.Count: 0 } empty)
        {
            (parent, index) = (empty.Parent, IndexOf(empty));
            PlanEdit.Take([empty]);
        }
        return parent.Items.Skip(Math.Min(index, parent.Items.Count - 1)).Take(1);
    }

    /// <summary>根据行内纵向比例或闭合循环条解析拖拽落点。</summary>
    public static FlowDropTarget ResolveRowDrop(StepRow row, double ratio, LoopEdit? closingLoop = null)
    {
        if (closingLoop is not null)
            return new(new(closingLoop.Parent, IndexOf(closingLoop) + 1), row, DropZone.AfterLoop);
        if (row.Item is LoopEdit loop)
            return ratio < 0.35
                ? new(new(loop.Parent, IndexOf(loop)), row, DropZone.Before)
                : new(new(loop, 0), row, DropZone.Inside);
        var step = (StepEdit)row.Item;
        return ratio < 0.5
            ? new(new(step.Parent, IndexOf(step)), row, DropZone.Before)
            : new(new(step.Parent, IndexOf(step) + 1), row, DropZone.After);
    }

    private static bool AreContiguous(IReadOnlyList<ItemEdit> items, IItemContainer source, int start)
    {
        if (start + items.Count > source.Items.Count) return false;
        for (var i = 0; i < items.Count; i++)
            if (!ReferenceEquals(source.Items[start + i], items[i])) return false;
        return true;
    }

    private static void RemoveEmptyLoops(IItemContainer container)
    {
        while (container is LoopEdit { Items.Count: 0 } empty)
        {
            container = empty.Parent;
            PlanEdit.Take([empty]);
        }
    }
}
