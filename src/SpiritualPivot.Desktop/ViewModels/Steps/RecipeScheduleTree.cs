using SpiritualPivot.Kernel.Recipes;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>可容纳时序阶段与循环的容器：根列表或某个时序循环。</summary>
public interface IScheduleContainer
{
    List<ScheduleNodeEdit> Items { get; }
}

/// <summary>时序树中的可编辑节点：单个运行阶段或循环容器。</summary>
public abstract class ScheduleNodeEdit : EditNode
{
    internal IScheduleContainer Parent { get; set; } = null!;
    public int Depth { get; private set; }
    public IReadOnlyList<int> DepthRails { get; private set; } = [];
    public bool IsSelected { get; private set; }
    public string Error { get; private set; } = "";
    public bool HasError => Error.Length > 0;
    public bool IsLoop => this is TimingLoopEdit;
    public bool IsStage => this is TimingStageEdit;

    internal void SetDepth(int depth)
    {
        if (Depth == depth && DepthRails.Count == depth) return;
        Depth = depth;
        DepthRails = depth == 0 ? [] : [.. Enumerable.Range(0, depth)];
        Notify(nameof(Depth), nameof(DepthRails));
    }

    internal void SetSelected(bool selected)
    {
        if (IsSelected == selected) return;
        IsSelected = selected;
        Notify(nameof(IsSelected));
    }

    internal void SetError(string error)
    {
        if (Error == error) return;
        Error = error;
        Notify(nameof(Error), nameof(HasError));
    }

    internal abstract ScheduleNodeEdit Clone();
}

/// <summary>管理时序阶段与嵌套循环树的结构变更与连续多选。</summary>
public sealed class ScheduleTreeEdit : IScheduleContainer
{
    public List<ScheduleNodeEdit> Items { get; } = [];
    public IReadOnlyList<ScheduleNodeEdit> Rows { get; private set; } = [];
    public IReadOnlyList<ScheduleNodeEdit> Marked { get; private set; } = [];
    public ScheduleNodeEdit? Anchor { get; private set; }
    public ScheduleNodeEdit? Lead { get; private set; }
    public bool HasMarked => Marked.Count > 0;
    public bool CanUngroup => Marked is [TimingLoopEdit];
    public bool CanMoveUp => HasMarked && IndexOf(Marked[0]) > 0;
    public bool CanMoveDown => HasMarked && IndexOf(Marked[^1]) < Marked[^1].Parent.Items.Count - 1;

    public void Load(IReadOnlyList<RecipeScheduleItem> items, Action onEdited)
    {
        Items.Clear();
        Insert(this, 0, ReadNodes(items, onEdited));
        RebuildRows();
        SetMarked(Rows.Take(1));
    }

    public (IReadOnlyList<RecipeScheduleItem> Items, Dictionary<RecipeScheduleItem, ScheduleNodeEdit> Sources) Build()
    {
        var sources = new Dictionary<RecipeScheduleItem, ScheduleNodeEdit>(ReferenceEqualityComparer.Instance);
        return (BuildItems(this), sources);

        RecipeScheduleItem[] BuildItems(IScheduleContainer container) => [.. container.Items.Select(node =>
        {
            RecipeScheduleItem result = node is TimingLoopEdit loop
                ? new RecipeStageLoop(loop.Count, BuildItems(loop))
                : ((TimingStageEdit)node).ToModel();
            sources.Add(result, node);
            return result;
        })];
    }

    public void Select(ScheduleNodeEdit item, bool extend = false)
    {
        if (extend && Anchor is { } anchor && ReferenceEquals(anchor.Parent, item.Parent))
        {
            var (from, to) = (Math.Min(IndexOf(anchor), IndexOf(item)), Math.Max(IndexOf(anchor), IndexOf(item)));
            (Marked, Lead) = (item.Parent.Items[from..(to + 1)], item);
            SyncSelectionFlags();
            return;
        }
        SetMarked([item]);
    }

    public TimingStageEdit AddStage(Guid? defaultPackId, Action onEdited)
    {
        var stage = new TimingStageEdit(defaultPackId, "", "min", "1", onEdited);
        var (parent, index) = Lead is { } lead ? (lead.Parent, IndexOf(lead) + 1) : (this, Items.Count);
        Insert(parent, index, [stage]);
        RebuildRows();
        SetMarked([stage]);
        return stage;
    }

    public TimingLoopEdit? Group(Action onEdited)
    {
        if (!HasMarked) return null;
        var (items, parent, index) = (Marked, Marked[0].Parent, IndexOf(Marked[0]));
        var loop = new TimingLoopEdit("2", onEdited);
        Take(items);
        Insert(loop, 0, items);
        Insert(parent, index, [loop]);
        RebuildRows();
        SetMarked([loop]);
        return loop;
    }

    public bool Ungroup()
    {
        if (!CanUngroup || Marked is not [TimingLoopEdit loop]) return false;
        var (parent, index, children) = (loop.Parent, IndexOf(loop), loop.Items.ToArray());
        Take([loop]);
        Insert(parent, index, children);
        RebuildRows();
        SetMarked(children);
        return true;
    }

    public IReadOnlyList<ScheduleNodeEdit> Duplicate()
    {
        if (!HasMarked) return [];
        var last = Marked[^1];
        ScheduleNodeEdit[] copies = [.. Marked.Select(item => item.Clone())];
        Insert(last.Parent, IndexOf(last) + 1, copies);
        RebuildRows();
        SetMarked(copies);
        return copies;
    }

    public bool Move(int delta)
    {
        if (!(delta < 0 ? CanMoveUp : CanMoveDown)) return false;
        var parent = Marked[0].Parent;
        var index = IndexOf(Marked[0]);
        ScheduleNodeEdit[] moving = [.. Marked];
        Take(moving);
        Insert(parent, index + delta, moving);
        RebuildRows();
        SyncSelectionFlags();
        return true;
    }

    public bool Delete()
    {
        if (!HasMarked) return false;
        var (parent, index) = (Marked[0].Parent, IndexOf(Marked[0]));
        Take(Marked);
        while (parent is TimingLoopEdit { Items.Count: 0 } empty)
        {
            (parent, index) = (empty.Parent, IndexOf(empty));
            Take([empty]);
        }
        RebuildRows();
        SetMarked(parent.Items.Skip(Math.Min(index, Math.Max(0, parent.Items.Count - 1))).Take(1));
        return true;
    }

    public IReadOnlyList<TimingStageEdit> AllStages() => [.. Rows.OfType<TimingStageEdit>()];

    private void RebuildRows()
    {
        var list = new List<ScheduleNodeEdit>();
        Collect(this, 0);
        Rows = list;

        void Collect(IScheduleContainer container, int depth)
        {
            foreach (var node in container.Items)
            {
                node.SetDepth(depth);
                list.Add(node);
                if (node is TimingLoopEdit loop) Collect(loop, depth + 1);
            }
        }
    }

    private void SetMarked(IEnumerable<ScheduleNodeEdit> items)
    {
        Marked = [.. items];
        (Anchor, Lead) = (Marked.FirstOrDefault(), Marked.LastOrDefault());
        SyncSelectionFlags();
    }

    private void SyncSelectionFlags()
    {
        var selected = new HashSet<ScheduleNodeEdit>(Marked, ReferenceEqualityComparer.Instance);
        foreach (var row in Rows) row.SetSelected(selected.Contains(row));
    }

    private static ScheduleNodeEdit[] ReadNodes(IReadOnlyList<RecipeScheduleItem> items, Action onEdited) =>
        [.. items.Select(ScheduleNodeEdit (item) =>
        {
            if (item is RecipeStage stage) return TimingStageEdit.FromModel(stage, onEdited);
            var loop = (RecipeStageLoop)item;
            var edit = new TimingLoopEdit(loop.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), onEdited);
            Insert(edit, 0, ReadNodes(loop.Items, onEdited));
            return edit;
        })];

    internal static void Insert(IScheduleContainer parent, int index, IReadOnlyList<ScheduleNodeEdit> items)
    {
        foreach (var item in items) item.Parent = parent;
        parent.Items.InsertRange(index, items);
    }

    private static void Take(IReadOnlyList<ScheduleNodeEdit> items) =>
        items[0].Parent.Items.RemoveRange(IndexOf(items[0]), items.Count);

    private static int IndexOf(ScheduleNodeEdit item) => item.Parent.Items.IndexOf(item);
}
