using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>搭积木式流程编辑页：取用内核内置功能编排先后。</summary>
public sealed class StepEditorViewModel : EditNode
{
    private readonly Func<BurnInRecipe, RecipeDocument> _save;
    private StepPlanAnalysis _analysis = null!;
    private IReadOnlyDictionary<ItemEdit, PlanMoment> _moments = null!;
    private IReadOnlyDictionary<PlanItem, ItemEdit> _items = null!;
    private ItemEdit? _anchor, _lead;

    /// <param name="save">写入文件并返回保存后的内容。</param>
    public StepEditorViewModel(RecipeDocument document, Func<BurnInRecipe, RecipeDocument> save)
    {
        (Document, _save) = (document, save);
        (Name, ProductName) = (document.Recipe.Name, document.Recipe.ProductName);
        Blocks = [.. FlowFunctions.All.Select(function => new FlowBlockOption(function))];
        Plan = PlanEdit.Read(document.Recipe.Plan);
        Plan.StructureChanged += () => { RebuildRows(); MarkDirty(); };
        Plan.Edited += () => { Analyse(); MarkDirty(); };
        SetMarked(Plan.Items.Take(1));
        RebuildRows();
        IsDirty = false;
    }

    public RecipeDocument Document { get; private set; }
    public PlanEdit Plan { get; }
    public IReadOnlyList<FlowBlockOption> Blocks { get; }
    public bool IsDirty { get; private set; }
    public IReadOnlyList<StepRow> Rows { get; private set; } = [];
    public bool HasRows => Rows.Count > 0;

    /// <summary>有竖线的成对功能，按第一次出现的先后。</summary>
    public IReadOnlyList<FlowFunction> Lanes { get; private set; } = [];

    /// <summary>保存结果，再次修改后清空。</summary>
    public string Message { get; private set; } = "";

    /// <summary>选中的相邻几项，都在同一处。</summary>
    public IReadOnlyList<ItemEdit> Marked { get; private set; } = [];
    public bool HasMarked => Marked.Count > 0;
    public bool CanUngroup => Marked is [LoopEdit];
    public bool CanMoveUp => HasMarked && FlowPlanOps.IndexOf(Marked[0]) > 0;
    public bool CanMoveDown => HasMarked && FlowPlanOps.IndexOf(Marked[^1]) < Marked[^1].Parent.Items.Count - 1;
    public bool CanFillPairs => _analysis.Unfinished.Count > 0;
    public IReadOnlyList<string> PlacementOptions { get; } = ["选中后", "选中前", "开头", "末尾"];
    public InsertPlacement Placement { get; private set; } = InsertPlacement.AfterSelected;

    public int PlacementIndex
    {
        get => (int)Placement;
        set
        {
            if (value < 0 || value >= PlacementOptions.Count || value == (int)Placement) return;
            Placement = (InsertPlacement)value;
            Notify(nameof(Placement), nameof(PlacementIndex));
            ShowInsertable();
        }
    }

    public string? Name
    {
        get;
        set => SetText(ref field, value, nameof(Name));
    }

    public string? ProductName
    {
        get;
        set => SetText(ref field, value, nameof(ProductName));
    }

    /// <summary>列表换内容时会短暂写入空值，忽略。</summary>
    public StepRow? SelectedRow
    {
        get => Rows.FirstOrDefault(row => row.Item == _lead);
        set
        {
            if (value is not null && value.Item != _lead) Select(value.Item);
        }
    }

    /// <param name="extend">与起点在同一处时，选中之间的全部。</param>
    public void Select(ItemEdit item, bool extend = false)
    {
        if (extend && _anchor is { } anchor && anchor.Parent == item.Parent)
        {
            var (from, to) = (Math.Min(FlowPlanOps.IndexOf(anchor), FlowPlanOps.IndexOf(item)),
                Math.Max(FlowPlanOps.IndexOf(anchor), FlowPlanOps.IndexOf(item)));
            (Marked, _lead) = (item.Parent.Items[from..(to + 1)], item);
        }
        else SetMarked([item]);
        ShowSelection();
    }

    /// <summary>当前点击积木栏时的目标槽位。</summary>
    public FlowSlot ActiveInsertSlot() => FlowPlanOps.ResolveInsertSlot(Plan, Marked, Placement);

    /// <summary>判断指定功能能否放到目标槽位。</summary>
    public bool CanInsertAt(FlowFunction function, bool isEnd, FlowSlot slot) =>
        slot.Index >= 0 && slot.Index <= slot.Container.Items.Count &&
        FlowFunctions.CanInsert(function, isEnd, FlowPlanOps.RunningAt(slot, _moments, _analysis.Remaining));

    /// <summary>把指定功能插入到精确槽位并选中。</summary>
    public void InsertAt(FlowFunction function, bool isEnd, FlowSlot slot)
    {
        if (slot.Index < 0 || slot.Index > slot.Container.Items.Count) return;
        var step = new StepEdit(function.Code, isEnd);
        Apply([step], () => PlanEdit.Insert(slot.Container, slot.Index, step));
    }

    /// <summary>按当前插入位置添加一步。</summary>
    public void Add(FlowFunction function, bool isEnd) => InsertAt(function, isEnd, ActiveInsertSlot());

    public bool CanMoveTo(IReadOnlyList<ItemEdit> items, FlowSlot target) => FlowPlanOps.CanMoveTo(items, target);

    /// <summary>把连续项移到目标槽位，支持跨循环移动。</summary>
    public bool MoveTo(IReadOnlyList<ItemEdit> items, FlowSlot target)
    {
        if (!FlowPlanOps.CanMoveTo(items, target)) return false;
        ItemEdit[] moving = [.. items];
        var anchor = moving.Contains(_anchor) ? _anchor : moving[0];
        var lead = moving.Contains(_lead) ? _lead : moving[^1];
        Apply(moving, () => FlowPlanOps.MoveTo(Plan, moving, target));
        (_anchor, _lead) = (anchor, lead);
        return true;
    }

    public void Group()
    {
        if (!HasMarked) return;
        var (items, parent, index, loop) = (Marked, Marked[0].Parent, FlowPlanOps.IndexOf(Marked[0]), new LoopEdit(Plan, "2"));
        Apply([loop], () =>
        {
            PlanEdit.Take(items);
            PlanEdit.Insert(loop, 0, items);
            PlanEdit.Insert(parent, index, loop);
        });
    }

    public void Ungroup()
    {
        if (Marked is not [LoopEdit loop]) return;
        var (parent, index, items) = (loop.Parent, FlowPlanOps.IndexOf(loop), loop.Items.ToArray());
        Apply(items, () =>
        {
            PlanEdit.Take([loop]);
            PlanEdit.Insert(parent, index, items);
        });
    }

    public void Copy()
    {
        if (Marked is not [.., var last]) return;
        ItemEdit[] copies = [.. Marked.Select(item => item.Clone())];
        Apply(copies, () => PlanEdit.Insert(last.Parent, FlowPlanOps.IndexOf(last) + 1, copies));
    }

    /// <summary>删除后变空的循环一起删除。</summary>
    public void Delete()
    {
        if (!HasMarked) return;
        var items = Marked;
        Plan.Change(() => SetMarked(FlowPlanOps.Delete(items)));
    }

    /// <param name="offset">-1 为上移，1 为下移。</param>
    public void Move(int offset)
    {
        if (!(offset < 0 ? CanMoveUp : CanMoveDown)) return;
        var index = FlowPlanOps.IndexOf(Marked[0]);
        MoveTo(Marked, new(Marked[0].Parent, offset < 0 ? index - 1 : index + Marked.Count + 1));
    }

    /// <summary>缺少的后一半补在前一半所在的循环末尾，后做的先补。</summary>
    public void FillPairs()
    {
        if (!CanFillPairs) return;
        var steps = _analysis.Unfinished.Reverse().Select(item => (StepEdit)_items[item]).ToArray();
        StepEdit[] ends = [.. steps.Select(step => new StepEdit(step.FunctionCode, isEnd: true))];
        Apply([ends[^1]], () =>
        {
            foreach (var (step, end) in steps.Zip(ends)) PlanEdit.Insert(step.Parent, step.Parent.Items.Count, end);
        });
    }

    /// <summary>有错误时说明原因，不能保存。</summary>
    public bool Check() => TryBuild() is not null;

    /// <returns>有错误时不保存，返回 false。</returns>
    public bool Save()
    {
        if (TryBuild() is not { } recipe) return false;
        Document = _save(recipe);
        IsDirty = false;
        Notify(nameof(Document), nameof(IsDirty));
        ShowMessage("已保存");
        return true;
    }

    private BurnInRecipe? TryBuild()
    {
        var message = _analysis.Problems.Count > 0 ? $"有 {_analysis.Problems.Count} 处问题，没有保存" : "";
        BurnInRecipe? recipe = null;
        try { recipe = new(Name ?? "", ProductName ?? "") { Plan = Plan.Items.Count == 0 ? null : Plan.Build().Plan }; }
        catch (ArgumentException ex) { message = ex.Message.Split(" (Parameter")[0]; }
        ShowMessage(message);
        return message.Length == 0 ? recipe : null;
    }

    private void Apply(IReadOnlyList<ItemEdit> select, Action action) => Plan.Change(() =>
    {
        action();
        SetMarked(select);
    });

    private void SetMarked(IEnumerable<ItemEdit> items)
    {
        Marked = [.. items];
        (_anchor, _lead) = (Marked.FirstOrDefault(), Marked.LastOrDefault());
    }

    private void RebuildRows()
    {
        Lanes = [.. Plan.AllSteps().Select(step => step.Function).OfType<FlowFunction>().Where(function => function.IsPair).Distinct()];
        Rows = StepRow.Create(Plan, Lanes.Count);
        Notify(nameof(Lanes), nameof(Rows), nameof(HasRows));
        Analyse();
    }

    private void Analyse()
    {
        (var plan, _items) = Plan.Build();
        _analysis = StepPlanAnalysis.Run(plan);
        _moments = _analysis.Moments.ToDictionary(moment => _items[moment.Item]);
        var problems = _analysis.Problems.ToLookup(item => _items[item.Item], item => item.Message.TrimEnd('。'));
        foreach (var row in Rows) row.SetProblem(string.Join("；", problems[row.Item]));
        Notify(nameof(CanFillPairs));
        ShowSelection();
    }

    private void ShowSelection()
    {
        var partner = Marked is [StepEdit only] && _moments.TryGetValue(only, out var moment) &&
            _analysis.Partners.TryGetValue((PlanStep)moment.Item, out var other) ? _items[other] : null;
        var linked = partner is null ? null : ((StepEdit)Marked[0]).Function;
        var rows = Rows.Where(row => _moments.ContainsKey(row.Item)).ToArray();
        var ends = rows.Index().Where(item => partner is not null && (item.Item.Item == partner || item.Item.Item == Marked[0]))
            .Select(item => item.Index).ToArray();
        foreach (var (index, row) in rows.Index())
        {
            var isBetween = ends is [var from, var to] && index >= from && index <= to;
            for (var lane = 0; lane < Lanes.Count; lane++)
                row.Cells[lane].Set(LaneCell.ShapeOf(_moments[row.Item], Lanes[lane].Code), isBetween && Lanes[lane] == linked);
        }

        foreach (var row in Rows) row.SetSelection(Marked.Contains(row.Item), row.Item == partner);
        ShowInsertable();
        Notify(nameof(Marked), nameof(SelectedRow), nameof(HasMarked), nameof(CanUngroup), nameof(CanMoveUp), nameof(CanMoveDown));
    }

    private void ShowInsertable()
    {
        var running = FlowPlanOps.RunningAt(ActiveInsertSlot(), _moments, _analysis.Remaining);
        foreach (var block in Blocks)
            block.SetInsertable(FlowFunctions.CanInsert(block.Function, false, running),
                block.IsPair && FlowFunctions.CanInsert(block.Function, true, running));
    }

    private void SetText(ref string? target, string? value, string name)
    {
        if (target == value) return;
        target = value;
        Notify(name);
        MarkDirty();
    }

    private void MarkDirty()
    {
        IsDirty = true;
        Notify(nameof(IsDirty));
        ShowMessage("");
    }

    private void ShowMessage(string text)
    {
        Message = text;
        Notify(nameof(Message));
    }
}
