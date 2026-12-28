using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>独立测试流程编排页：搭积木维护步骤顺序、循环与配对校验。</summary>
public sealed class FlowEditorViewModel : EditNode
{
    private readonly Func<TestFlow, FlowDocument> _save;
    private string? _name;
    private StepPlanAnalysis _analysis = null!;
    private IReadOnlyDictionary<ItemEdit, PlanMoment> _moments = null!;
    private IReadOnlyDictionary<PlanItem, ItemEdit> _items = null!;
    private ItemEdit? _anchor, _lead;

    /// <param name="save">写入 .flow 文件并返回保存后的文档。</param>
    public FlowEditorViewModel(FlowDocument document, Func<TestFlow, FlowDocument> save)
    {
        (Document, _save) = (document, save);
        _name = document.Flow.Name;
        Blocks = [.. FlowFunctions.All.Select(function => new FlowBlockOption(function))];
        BlockGroups = [.. Blocks.GroupBy(item => item.Category).Select(group => new FlowBlockGroup(group.Key, [.. group]))];
        Plan = PlanEdit.Read(document.Flow.Plan);
        Plan.StructureChanged += () => { RebuildRows(); MarkDirty(); };
        Plan.Edited += () => { Analyse(); MarkDirty(); };
        SetMarked(Plan.Items.Take(1));
        RebuildRows();
        IsDirty = false;
    }

    public FlowDocument Document { get; private set; }
    public PlanEdit Plan { get; }
    public IReadOnlyList<FlowBlockOption> Blocks { get; }
    public IReadOnlyList<FlowBlockGroup> BlockGroups { get; }
    public bool IsDirty { get; private set; }
    public IReadOnlyList<StepRow> Rows { get; private set; } = [];
    public bool HasRows => Rows.Count > 0;
    public IReadOnlyList<FlowLane> Lanes { get; private set; } = [];
    public string Message { get; private set; } = "";
    public IReadOnlyList<ItemEdit> Marked { get; private set; } = [];
    public bool HasMarked => Marked.Count > 0;
    public bool HasHold => Plan.AllSteps().Any(step => step.IsHold);
    public bool CanGroup => HasMarked && !FlowPlanOps.ContainsHold(Marked);
    public bool CanCopy => HasMarked && !FlowPlanOps.ContainsHold(Marked);
    public bool CanUngroup => Marked is [LoopEdit];
    public bool CanMoveUp => HasMarked && FlowPlanOps.IndexOf(Marked[0]) > 0;
    public bool CanMoveDown => HasMarked && FlowPlanOps.IndexOf(Marked[^1]) < Marked[^1].Parent.Items.Count - 1;
    public bool CanFillPairs => _analysis.Unfinished.Count > 0;

    public string? Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            Notify(nameof(Name));
            MarkDirty();
        }
    }

    /// <summary>列表换内容时会短暂写入空值，忽略。</summary>
    public StepRow? SelectedRow
    {
        get => Rows.FirstOrDefault(row => row.Item == _lead);
        set { if (value is not null && value.Item != _lead) Select(value.Item); }
    }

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

    public FlowSlot ActiveInsertSlot() => FlowPlanOps.ResolveInsertSlot(Plan, Marked);

    public bool CanInsertAt(FlowFunction function, bool isEnd, FlowSlot slot)
    {
        if (slot.Index < 0 || slot.Index > slot.Container.Items.Count) return false;
        if (FlowFunctions.IsHold(function.Code))
            return !isEnd && ReferenceEquals(slot.Container, Plan) && !HasHold;
        return FlowFunctions.CanInsert(function, isEnd, FlowPlanOps.RunningAt(slot, _moments, _analysis.Remaining));
    }

    public void InsertAt(FlowFunction function, bool isEnd, FlowSlot slot)
    {
        if (slot.Index < 0 || slot.Index > slot.Container.Items.Count) return;
        if (!function.IsPair && isEnd) return;
        if (FlowFunctions.IsHold(function.Code) && !CanInsertAt(function, isEnd, slot)) return;
        var delay = FlowFunctions.IsTiming(function.Code) && !isEnd ? StepDelay.Default : null;
        string? contactor = null;
        if (FlowFunctions.IsPlc(function.Code))
        {
            var running = FlowPlanOps.RunningAt(slot, _moments, _analysis.Remaining);
            contactor = (isEnd
                ? PlcContactorTypes.All.FirstOrDefault(ct => running.Contains(FlowFunctions.PairKey(FlowFunctions.Plc.Code, ct.Code)))
                : PlcContactorTypes.All.FirstOrDefault(ct => !running.Contains(FlowFunctions.PairKey(FlowFunctions.Plc.Code, ct.Code)))
                ?? PlcContactorTypes.Default)?.Code ?? PlcContactorTypes.Default.Code;
        }
        var step = new StepEdit(Plan, Guid.CreateVersion7(), function.Code, isEnd, delay, contactor);
        Apply([step], () => PlanEdit.Insert(slot.Container, slot.Index, step));
    }

    public void Add(FlowFunction function, bool isEnd) => InsertAt(function, isEnd, ActiveInsertSlot());

    public bool CanMoveTo(IReadOnlyList<ItemEdit> items, FlowSlot target) => FlowPlanOps.CanMoveTo(items, target);

    public bool MoveTo(IReadOnlyList<ItemEdit> items, FlowSlot target)
    {
        if (!CanMoveTo(items, target)) return false;
        ItemEdit[] moving = [.. items];
        var anchor = moving.Contains(_anchor) ? _anchor : moving[0];
        var lead = moving.Contains(_lead) ? _lead : moving[^1];
        Apply(moving, () => FlowPlanOps.MoveTo(moving, target));
        var leadChanged = !ReferenceEquals(_lead, lead);
        (_anchor, _lead) = (anchor, lead);
        if (leadChanged) Notify(nameof(SelectedRow));
        return true;
    }

    public void Group()
    {
        if (!CanGroup) return;
        var (items, parent, index, loop) = (Marked, Marked[0].Parent, FlowPlanOps.IndexOf(Marked[0]), new LoopEdit(Plan, "2"));
        Apply([loop], () => { PlanEdit.Take(items); PlanEdit.Insert(loop, 0, items); PlanEdit.Insert(parent, index, loop); });
    }

    public void Ungroup()
    {
        if (!CanUngroup || Marked is not [LoopEdit loop]) return;
        var (parent, index, items) = (loop.Parent, FlowPlanOps.IndexOf(loop), loop.Items.ToArray());
        Apply(items, () => { PlanEdit.Take([loop]); PlanEdit.Insert(parent, index, items); });
    }

    public void Copy()
    {
        if (!CanCopy || Marked is not [.., var last]) return;
        ItemEdit[] copies = [.. Marked.Select(item => item.Clone())];
        Apply(copies, () => PlanEdit.Insert(last.Parent, FlowPlanOps.IndexOf(last) + 1, copies));
    }

    public void Delete()
    {
        if (!HasMarked) return;
        var items = Marked;
        Plan.Change(() => SetMarked(FlowPlanOps.Delete(items)));
    }

    public void Move(int offset)
    {
        if (!(offset < 0 ? CanMoveUp : CanMoveDown)) return;
        var index = FlowPlanOps.IndexOf(Marked[0]);
        MoveTo(Marked, new(Marked[0].Parent, offset < 0 ? index - 1 : index + Marked.Count + 1));
    }

    public void FillPairs()
    {
        if (!CanFillPairs) return;
        var steps = _analysis.Unfinished.Reverse().Select(item => (StepEdit)_items[item]).ToArray();
        StepEdit[] ends = [.. steps.Select(step => new StepEdit(Plan, Guid.CreateVersion7(), step.FunctionCode, isEnd: true, contactor: step.ContactorCode))];
        Apply([ends[^1]], () => { foreach (var (step, end) in steps.Zip(ends)) PlanEdit.Insert(step.Parent, step.Parent.Items.Count, end); });
    }

    public bool Check() => TryBuild() is not null;

    public bool Save()
    {
        if (TryBuild() is not { } flow) return false;
        Document = _save(flow);
        IsDirty = false;
        Notify(nameof(Document), nameof(IsDirty));
        ShowMessage("已保存");
        return true;
    }

    private TestFlow? TryBuild()
    {
        var message = _analysis.Problems.Count > 0 ? $"有 {_analysis.Problems.Count} 处问题，没有保存" : "";
        TestFlow? flow = null;
        try { flow = new(Document.Flow.Id, Name ?? "", Plan.Build().Plan); }
        catch (ArgumentException ex) { message = ex.Message.Split(" (Parameter")[0]; }
        ShowMessage(message);
        return message.Length == 0 ? flow : null;
    }

    private void Apply(IReadOnlyList<ItemEdit> select, Action action) => Plan.Change(() => { action(); SetMarked(select); });

    private void SetMarked(IEnumerable<ItemEdit> items)
    {
        Marked = [.. items];
        (_anchor, _lead) = (Marked.FirstOrDefault(), Marked.LastOrDefault());
    }

    private void RebuildRows()
    {
        Lanes = [.. Plan.AllSteps().Where(step => step.IsPair).Select(step => new FlowLane(step.PairKey, step.LaneLabel)).Distinct()];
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
        var linkedKey = partner is null ? null : ((StepEdit)Marked[0]).PairKey;
        var rows = Rows.Where(row => _moments.ContainsKey(row.Item)).ToArray();
        var ends = rows.Index().Where(item => partner is not null && (item.Item.Item == partner || item.Item.Item == Marked[0]))
            .Select(item => item.Index).ToArray();
        foreach (var (index, row) in rows.Index())
        {
            var isBetween = ends is [var from, var to] && index >= from && index <= to;
            for (var lane = 0; lane < Lanes.Count; lane++)
                row.Cells[lane].Set(LaneCell.ShapeOf(_moments[row.Item], Lanes[lane].Key), isBetween && Lanes[lane].Key == linkedKey);
        }

        foreach (var row in Rows) row.SetSelection(Marked.Contains(row.Item), row.Item == partner);
        ShowInsertable();
        Notify(nameof(Marked), nameof(SelectedRow), nameof(HasMarked), nameof(HasHold), nameof(CanGroup), nameof(CanCopy), nameof(CanUngroup), nameof(CanMoveUp), nameof(CanMoveDown));
    }

    private void ShowInsertable()
    {
        var slot = ActiveInsertSlot();
        foreach (var block in Blocks)
            block.SetInsertable(CanInsertAt(block.Function, false, slot),
                block.IsPair && CanInsertAt(block.Function, true, slot));
    }

    private void MarkDirty() { IsDirty = true; Notify(nameof(IsDirty)); ShowMessage(""); }
    private void ShowMessage(string text) { Message = text; Notify(nameof(Message)); }
}
