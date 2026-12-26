using System.ComponentModel;
using System.Globalization;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>草稿中可以编辑的一部分。</summary>
public abstract class EditNode : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}

/// <summary>能放步骤和循环的地方：整个编排或一个循环。</summary>
public interface IItemContainer
{
    List<ItemEdit> Items { get; }
}

public abstract class ItemEdit : EditNode
{
    internal IItemContainer Parent { get; set; } = null!;
    internal abstract ItemEdit Clone();
}

/// <summary>流程中带稳定标识的一个步骤。</summary>
public sealed class StepEdit(Guid stepId, string functionCode, bool isEnd) : ItemEdit
{
    public Guid StepId { get; } = stepId;
    public string FunctionCode { get; } = functionCode;
    public bool IsEnd { get; } = isEnd;
    public FlowFunction? Function { get; } = FlowFunctions.Find(functionCode);
    public bool IsPair => Function?.IsPair == true;
    public bool IsUnknown => Function is null;
    public string DisplayName => Function?.TextOf(IsEnd) ?? FunctionCode;

    internal override ItemEdit Clone() => new StepEdit(Guid.CreateVersion7(), FunctionCode, IsEnd);
}

public sealed class LoopEdit(PlanEdit plan, string count) : ItemEdit, IItemContainer
{
    public List<ItemEdit> Items { get; } = [];

    /// <summary>保留用户输入的原文。</summary>
    public string? CountText
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(CountText), nameof(IsInvalid));
            plan.OnEdited();
        }
    } = count;

    /// <summary>不是正整数时为 0，由检查说明。</summary>
    internal int Count => int.TryParse(CountText, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
        CultureInfo.InvariantCulture, out var value) ? value : 0;

    public bool IsInvalid => Count < 1;

    internal override ItemEdit Clone()
    {
        var clone = new LoopEdit(plan, CountText ?? "");
        PlanEdit.Insert(clone, 0, [.. Items.Select(item => item.Clone())]);
        return clone;
    }
}

/// <summary>正在编辑的纯流程结构编排，允许暂时有错误。</summary>
public sealed class PlanEdit : IItemContainer
{
    private bool _isQuiet;

    public List<ItemEdit> Items { get; } = [];

    /// <summary>循环次数变化，行没有增减。</summary>
    internal event Action? Edited;

    /// <summary>步骤或循环有增减或移动。</summary>
    internal event Action? StructureChanged;

    internal void OnEdited()
    {
        if (!_isQuiet) Edited?.Invoke();
    }

    /// <summary>一次做完多项修改，最后只通知一次。</summary>
    internal void Change(Action action)
    {
        _isQuiet = true;
        try { action(); }
        finally { _isQuiet = false; }
        StructureChanged?.Invoke();
    }

    internal static void Insert(IItemContainer parent, int index, params IReadOnlyList<ItemEdit> items)
    {
        foreach (var item in items) item.Parent = parent;
        parent.Items.InsertRange(index, items);
    }

    /// <summary>移走同一处相邻的几项。</summary>
    internal static void Take(IReadOnlyList<ItemEdit> items) =>
        items[0].Parent.Items.RemoveRange(items[0].Parent.Items.IndexOf(items[0]), items.Count);

    internal IEnumerable<StepEdit> AllSteps() => StepsIn(this);

    private static IEnumerable<StepEdit> StepsIn(IItemContainer container) =>
        container.Items.SelectMany(item => item is LoopEdit loop ? StepsIn(loop) : [(StepEdit)item]);

    internal static PlanEdit Read(StepPlan? plan)
    {
        var edit = new PlanEdit();
        if (plan is not null) Insert(edit, 0, ReadItems(plan.Items));
        return edit;

        ItemEdit[] ReadItems(IReadOnlyList<PlanItem> items) => [.. items.Select(ItemEdit (item) =>
        {
            if (item is PlanStep step) return new StepEdit(step.StepId, step.FunctionCode, step.IsEnd);
            var loop = new LoopEdit(edit, ((PlanLoop)item).Count.ToString(CultureInfo.InvariantCulture));
            Insert(loop, 0, ReadItems(((PlanLoop)item).Items));
            return loop;
        })];
    }

    /// <summary>变成内核的编排，并记下每一项对应草稿中的哪一项。</summary>
    internal (StepPlan Plan, IReadOnlyDictionary<PlanItem, ItemEdit> Items) Build()
    {
        var sources = new Dictionary<PlanItem, ItemEdit>();
        return (new(BuildItems(this)), sources);

        PlanItem[] BuildItems(IItemContainer container) => [.. container.Items.Select(item =>
        {
            PlanItem result = item is LoopEdit loop
                ? new PlanLoop(loop.Count, BuildItems(loop))
                : new PlanStep(((StepEdit)item).StepId, ((StepEdit)item).FunctionCode, ((StepEdit)item).IsEnd);
            sources.Add(result, item);
            return result;
        })];
    }
}
