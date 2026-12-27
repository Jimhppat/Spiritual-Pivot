using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>竖线在一行中的样子。</summary>
public enum LaneShape { None, Start, Through, End }

/// <summary>流程编排表的一条成对竖线列。</summary>
public sealed record FlowLane(string Key, string Name);

/// <summary>一个成对功能在一行中的竖线。</summary>
public sealed class LaneCell : EditNode
{
    public LaneShape Shape { get; private set; }

    /// <summary>属于选中的那一对。</summary>
    public bool IsLinked { get; private set; }

    /// <summary>成对功能在这一项的前后有没有变化。</summary>
    internal static LaneShape ShapeOf(PlanMoment moment, string functionCode)
    {
        var (before, after) = (moment.Before.Contains(functionCode), moment.After.Contains(functionCode));
        // 循环行只看进入时的状态，里面的变化由各步骤显示。
        if (moment.Item is PlanLoop || before == after) return before ? LaneShape.Through : LaneShape.None;
        return before ? LaneShape.End : LaneShape.Start;
    }

    internal void Set(LaneShape shape, bool isLinked)
    {
        if (Shape == shape && IsLinked == isLinked) return;
        (Shape, IsLinked) = (shape, isLinked);
        Notify(nameof(Shape), nameof(IsLinked));
    }
}

/// <summary>流程编排表的一行。</summary>
public sealed class StepRow : EditNode
{
    private StepRow(ItemEdit item, int depth, string number, int lanes, IReadOnlyList<LoopEdit> closingLoops)
    {
        (Item, Depth, Number, ClosingLoops) = (item, depth, number, closingLoops);
        Cells = [.. Enumerable.Range(0, lanes).Select(_ => new LaneCell())];
    }

    public ItemEdit Item { get; }

    /// <summary>有几层循环，循环行算上自己。</summary>
    public int Depth { get; }

    /// <summary>步骤序号，循环为空。</summary>
    public string Number { get; }

    /// <summary>在本行之后结束的循环，由内向外排列。</summary>
    public IReadOnlyList<LoopEdit> ClosingLoops { get; }

    /// <summary>每条竖线一格，顺序与表头一致。</summary>
    public IReadOnlyList<LaneCell> Cells { get; }
    public string Problem { get; private set; } = "";
    public bool IsMarked { get; private set; }

    /// <summary>与选中的步骤成对。</summary>
    public bool IsPartner { get; private set; }

    internal void SetProblem(string text)
    {
        if (Problem == text) return;
        Problem = text;
        Notify(nameof(Problem));
    }

    internal void SetSelection(bool isMarked, bool isPartner)
    {
        if (IsMarked == isMarked && IsPartner == isPartner) return;
        (IsMarked, IsPartner) = (isMarked, isPartner);
        Notify(nameof(IsMarked), nameof(IsPartner));
    }

    /// <param name="lanes">表里有几条竖线。</param>
    internal static IReadOnlyList<StepRow> Create(PlanEdit plan, int lanes)
    {
        var rows = new List<StepRow>();
        var number = 0;
        Add(plan, 0, []);
        return rows;

        void Add(IItemContainer container, int depth, IReadOnlyList<LoopEdit> closing)
        {
            for (var index = 0; index < container.Items.Count; index++)
            {
                var item = container.Items[index];
                IReadOnlyList<LoopEdit> tail = index == container.Items.Count - 1 ? closing : [];
                if (item is LoopEdit loop)
                {
                    LoopEdit[] nested = [loop, .. tail];
                    rows.Add(new(loop, depth + 1, "", lanes, loop.Items.Count == 0 ? nested : []));
                    if (loop.Items.Count > 0) Add(loop, depth + 1, nested);
                }
                else rows.Add(new(item, depth, $"{++number}", lanes, tail));
            }
        }
    }
}
