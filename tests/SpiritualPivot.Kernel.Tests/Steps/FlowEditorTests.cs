using SpiritualPivot.Desktop.ViewModels.Steps;
using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>流程编辑器位置插入、互斥槽位校验、跨循环移动与拖拽落点测试。</summary>
public sealed class FlowEditorTests
{
    [Fact]
    public void InsertAt_PlacesKernelBlocksAtExactContainerAndIndex()
    {
        var editor = Open("+P (R)2 -P");
        var loop = (LoopEdit)editor.Plan.Items[1];

        editor.InsertAt(FlowFunctions.Reset, isEnd: false, new(editor.Plan, 0));
        editor.InsertAt(FlowFunctions.Load, isEnd: false, new(loop, 0));
        editor.InsertAt(FlowFunctions.Load, isEnd: true, new(loop, loop.Items.Count));
        editor.InsertAt(FlowFunctions.Reset, isEnd: false, new(editor.Plan, editor.Plan.Items.Count));

        Assert.Equal("R +P (+L R -L)2 -P [R]", Shape(editor));
        Assert.True(editor.IsDirty);
        Assert.True(editor.Check());
    }

    [Fact]
    public void Placement_AndCanInsertAt_RespectPairStateAndMutualExclusion()
    {
        var editor = Open("+P +C (R)2 -C -P");
        var power = editor.Blocks.Single(item => item.Code == "power");
        var discharge = editor.Blocks.Single(item => item.Code == "discharge");
        var loop = (LoopEdit)editor.Plan.Items[2];

        Assert.Equal((InsertPlacement.AfterSelected, false, true), (editor.Placement, power.CanOpen, power.CanClose));
        editor.PlacementIndex = (int)InsertPlacement.BeforeSelected;
        Assert.Equal((InsertPlacement.BeforeSelected, true, false), (editor.Placement, power.CanOpen, power.CanClose));
        editor.Add(FlowFunctions.Reset, isEnd: false);
        Assert.Equal("[R] +P +C (R)2 -C -P", Shape(editor));

        editor.PlacementIndex = (int)InsertPlacement.AtEnd;
        Assert.Equal((true, false), (power.CanOpen, power.CanClose));
        editor.Add(FlowFunctions.Reset, isEnd: false);
        Assert.Equal("R +P +C (R)2 -C -P [R]", Shape(editor));

        editor.PlacementIndex = (int)InsertPlacement.AtStart;
        editor.Add(FlowFunctions.Load, isEnd: false);
        Assert.Equal("[+L] R +P +C (R)2 -C -P R", Shape(editor));

        // 循环入口处：外层已开机且正在充电，不能再开机也不能同时开始放电。
        Assert.False(editor.CanInsertAt(FlowFunctions.Power, isEnd: false, new(loop, 0)));
        Assert.True(editor.CanInsertAt(FlowFunctions.Power, isEnd: true, new(loop, 0)));
        Assert.False(editor.CanInsertAt(FlowFunctions.Discharge, isEnd: false, new(loop, 0)));
        Assert.True(editor.CanInsertAt(FlowFunctions.Charge, isEnd: true, new(loop, 0)));
        Assert.True(editor.CanInsertAt(FlowFunctions.Reset, isEnd: false, new(loop, 0)));
        Assert.False(editor.CanInsertAt(FlowFunctions.Reset, isEnd: true, new(loop, 0)));
        Assert.False(editor.CanInsertAt(FlowFunctions.Reset, isEnd: false, new(loop, -1)));

        // 选中循环内步骤后，右侧“开始放电”按钮按互斥规则禁用。
        editor.PlacementIndex = (int)InsertPlacement.AfterSelected;
        editor.Select(loop.Items[0]);
        Assert.False(discharge.CanOpen);
    }

    [Fact]
    public void MoveTo_ReordersWithinSameContainer_AndRejectsNoOp()
    {
        var editor = Open("+P R -P");
        var items = editor.Plan.Items.ToArray();

        Assert.False(editor.CanMoveTo([items[1]], new(editor.Plan, 1)));
        Assert.False(editor.CanMoveTo([items[1]], new(editor.Plan, 2)));
        Assert.False(editor.MoveTo([items[1]], new(editor.Plan, 1)));

        Assert.True(editor.MoveTo([items[1]], new(editor.Plan, 0)));
        Assert.Equal("[R] +P -P", Shape(editor));

        Assert.True(editor.MoveTo([items[1]], new(editor.Plan, 3)));
        Assert.Equal("+P -P [R]", Shape(editor));
    }

    [Fact]
    public void MoveTo_SupportsCrossLoopMoves_CleansEmptyLoops_AndBlocksSelfNesting()
    {
        var editor = Open("+P ((R)3)2 -P");
        var outer = (LoopEdit)editor.Plan.Items[1];
        var inner = (LoopEdit)outer.Items[0];
        var reset = inner.Items[0];

        Assert.False(editor.CanMoveTo([outer], new(outer, 0)));
        Assert.False(editor.CanMoveTo([outer], new(inner, 0)));
        Assert.False(editor.MoveTo([outer], new(inner, 0)));

        Assert.True(editor.MoveTo([reset], new(editor.Plan, 3)));
        Assert.Equal("+P -P [R]", Shape(editor));

        editor = Open("+P +L -L (R)2 -P");
        var targetLoop = (LoopEdit)editor.Plan.Items[3];
        editor.Select(editor.Plan.Items[1]);
        editor.Select(editor.Plan.Items[2], extend: true);
        Assert.True(editor.MoveTo(editor.Marked, new(targetLoop, 1)));
        Assert.Equal("+P (R [+L -L])2 -P", Shape(editor));
    }

    [Fact]
    public void ResolveRowDrop_AndClosingLoops_MapNestedTargetsAccurately()
    {
        var editor = Open("+P (+L (R)3)2 -P");
        var outer = (LoopEdit)editor.Plan.Items[1];
        var inner = (LoopEdit)outer.Items[1];

        Assert.Empty(editor.Rows[0].ClosingLoops);
        Assert.Empty(editor.Rows[1].ClosingLoops);
        Assert.Empty(editor.Rows[3].ClosingLoops);
        Assert.Equal([inner, outer], editor.Rows[4].ClosingLoops);

        var beforeStep = FlowPlanOps.ResolveRowDrop(editor.Rows[0], 0.2);
        Assert.Equal((editor.Plan, 0, DropZone.Before), (beforeStep.Slot.Container, beforeStep.Slot.Index, beforeStep.Zone));
        var afterStep = FlowPlanOps.ResolveRowDrop(editor.Rows[0], 0.8);
        Assert.Equal((editor.Plan, 1, DropZone.After), (afterStep.Slot.Container, afterStep.Slot.Index, afterStep.Zone));

        var beforeLoop = FlowPlanOps.ResolveRowDrop(editor.Rows[1], 0.2);
        Assert.Equal((editor.Plan, 1, DropZone.Before), (beforeLoop.Slot.Container, beforeLoop.Slot.Index, beforeLoop.Zone));
        var insideLoop = FlowPlanOps.ResolveRowDrop(editor.Rows[1], 0.6);
        Assert.Equal((outer, 0, DropZone.Inside), (insideLoop.Slot.Container, insideLoop.Slot.Index, insideLoop.Zone));

        var afterInner = FlowPlanOps.ResolveRowDrop(editor.Rows[4], 1.0, inner);
        Assert.Equal((outer, 2, DropZone.AfterLoop), (afterInner.Slot.Container, afterInner.Slot.Index, afterInner.Zone));
        var afterOuter = FlowPlanOps.ResolveRowDrop(editor.Rows[4], 1.0, outer);
        Assert.Equal((editor.Plan, 2, DropZone.AfterLoop), (afterOuter.Slot.Container, afterOuter.Slot.Index, afterOuter.Zone));

        var emptyLoopEditor = Open(new StepPlan([new PlanLoop(2, [])]));
        Assert.Equal([(LoopEdit)emptyLoopEditor.Plan.Items[0]], emptyLoopEditor.Rows[0].ClosingLoops);
    }

    private static StepEditorViewModel Open(string shape) => Open(new StepPlan(Parse(shape)));

    private static StepEditorViewModel Open(StepPlan plan) =>
        new(new("flow.burnin", new("流程", "产品") { Plan = plan }, default), next => new("flow.burnin", next, default));

    private static List<PlanItem> Parse(string shape)
    {
        var position = 0;
        return Items();

        List<PlanItem> Items()
        {
            var items = new List<PlanItem>();
            while (position < shape.Length && shape[position] != ')')
            {
                var ch = shape[position++];
                if (ch == ' ') continue;
                if (ch == '(')
                {
                    var inner = Items();
                    items.Add(new PlanLoop(shape[position + 1] - '0', inner));
                    position += 2;
                }
                else if (ch == 'R') items.Add(new PlanStep("reset"));
                else
                {
                    var code = shape[position++] switch { 'P' => "power", 'L' => "load", 'C' => "charge", _ => "discharge" };
                    items.Add(new PlanStep(code, isEnd: ch == '-'));
                }
            }
            return items;
        }
    }

    private static string Shape(StepEditorViewModel editor)
    {
        Assert.Equal(editor.Rows.Where(row => row.IsMarked).Select(row => row.Item), editor.Marked);
        return Write(editor.Plan);

        string Write(IItemContainer container) => string.Join(" ", container.Items.Select(item => (item == editor.Marked.FirstOrDefault() ? "[" : "") +
            (item is LoopEdit loop ? $"({Write(loop)}){loop.CountText}" : Token((StepEdit)item)) + (item == editor.Marked.LastOrDefault() ? "]" : "")));

        static string Token(StepEdit step) => step.FunctionCode == "reset" ? "R" : (step.IsEnd ? "-" : "+") + step.FunctionCode switch
        {
            "power" => "P", "load" => "L", "charge" => "C", _ => "D"
        };
    }
}
