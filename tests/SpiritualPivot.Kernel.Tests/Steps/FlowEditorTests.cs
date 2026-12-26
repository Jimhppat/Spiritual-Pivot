using SpiritualPivot.Desktop.ViewModels.Steps;
using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>流程编辑器精确槽位插入、跨循环移动与拖拽落点测试。</summary>
public sealed class FlowEditorTests
{
    [Fact]
    public void InsertAt_PlacesKernelBlocksAtExactContainerAndIndex()
    {
        var editor = Open("(+L -L)2");
        var loop = (LoopEdit)editor.Plan.Items[0];

        editor.InsertAt(FlowFunctions.Power, isEnd: false, new(editor.Plan, 0));
        editor.InsertAt(FlowFunctions.Power, isEnd: true, new(editor.Plan, editor.Plan.Items.Count));
        editor.InsertAt(FlowFunctions.Power, isEnd: true, new(loop, 0));
        editor.InsertAt(FlowFunctions.Power, isEnd: false, new(loop, loop.Items.Count));

        Assert.Equal("+P (-P +L -L +P)2 -P", Shape(editor).Replace("[", "").Replace("]", ""));
        Assert.True(editor.IsDirty);
        Assert.True(editor.Check());
    }

    [Fact]
    public void DefaultAdd_AndCanInsertAt_RespectTargetSlotPairState()
    {
        var editor = Open("+P (+L -L)2 -P");
        var loop = (LoopEdit)editor.Plan.Items[1];

        // 默认点击插在选中项之后；空流程时插在开头。
        Assert.Equal(new(editor.Plan, 1), editor.ActiveInsertSlot());
        Assert.False(editor.CanInsertAt(FlowFunctions.Power, isEnd: false, new(loop, 0)));
        Assert.True(editor.CanInsertAt(FlowFunctions.Power, isEnd: true, new(loop, 0)));
        Assert.True(editor.CanInsertAt(FlowFunctions.Load, isEnd: false, new(loop, 0)));
        Assert.False(editor.CanInsertAt(FlowFunctions.Load, isEnd: true, new(loop, 0)));
        Assert.False(editor.CanInsertAt(FlowFunctions.Load, isEnd: false, new(loop, -1)));

        var empty = Open(new StepPlan([]));
        Assert.Equal(new(empty.Plan, 0), empty.ActiveInsertSlot());
        empty.Add(FlowFunctions.Power, isEnd: false);
        Assert.Equal("[+P]", Shape(empty));
    }

    [Fact]
    public void MoveTo_ReordersWithinSameContainer_AndRejectsNoOp()
    {
        var editor = Open("+P +L -L -P");
        var items = editor.Plan.Items.ToArray();

        Assert.False(editor.CanMoveTo([items[1]], new(editor.Plan, 1)));
        Assert.False(editor.CanMoveTo([items[1]], new(editor.Plan, 2)));
        Assert.False(editor.MoveTo([items[1]], new(editor.Plan, 1)));

        Assert.True(editor.MoveTo([items[1]], new(editor.Plan, 0)));
        Assert.Equal("[+L] +P -L -P", Shape(editor));

        Assert.True(editor.MoveTo([items[1]], new(editor.Plan, 4)));
        Assert.Equal("+P -L -P [+L]", Shape(editor));
    }

    [Fact]
    public void MoveTo_SupportsCrossLoopMoves_CleansEmptyLoops_AndBlocksSelfNesting()
    {
        var editor = Open("+P ((+L)3)2 -P");
        var outer = (LoopEdit)editor.Plan.Items[1];
        var inner = (LoopEdit)outer.Items[0];
        var load = inner.Items[0];

        Assert.False(editor.CanMoveTo([outer], new(outer, 0)));
        Assert.False(editor.CanMoveTo([outer], new(inner, 0)));
        Assert.False(editor.MoveTo([outer], new(inner, 0)));

        Assert.True(editor.MoveTo([load], new(editor.Plan, 3)));
        Assert.Equal("+P -P [+L]", Shape(editor));

        editor = Open("+P +L -L (+P -P)2 -P");
        var targetLoop = (LoopEdit)editor.Plan.Items[3];
        editor.Select(editor.Plan.Items[1]);
        editor.Select(editor.Plan.Items[2], extend: true);
        Assert.True(editor.MoveTo(editor.Marked, new(targetLoop, 1)));
        Assert.Equal("+P (+P [+L -L] -P)2 -P", Shape(editor));
    }

    [Fact]
    public void ResolveRowDrop_AndClosingLoops_MapNestedTargetsAccurately()
    {
        var editor = Open("+P (+L (-L)3)2 -P");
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

    [Fact]
    public void WaitStep_DefaultsTo500Ms_SupportsSwitchingUnitsLegacyConversionAndCloning()
    {
        TestFlow? saved = null;
        var editor = new FlowEditorViewModel(
            new("delay.flow", new TestFlow(Guid.CreateVersion7(), "含延时流程", new StepPlan([])), default),
            next => { saved = next; return new("delay.flow", next, default); });

        editor.Add(FlowFunctions.Power, isEnd: false);
        editor.Add(FlowFunctions.Wait, isEnd: false);
        editor.Add(FlowFunctions.Power, isEnd: true);

        // 新插入的延时步骤默认 500 ms，开箱即合法，可直接保存。
        var wait = Assert.IsType<StepEdit>(editor.Plan.Items[1]);
        Assert.True(wait.IsTiming);
        Assert.Equal(("500", 0, "ms", false), (wait.DelayText, wait.DelayUnitIndex, wait.DelayUnitCode, wait.IsDelayInvalid));
        Assert.True(editor.Save());
        Assert.Equal((500d, "ms"), (((PlanStep)saved!.Plan.Items[1]).Delay!.Duration.Number, ((PlanStep)saved.Plan.Items[1]).Delay!.Unit));

        wait.DelayText = "0";
        Assert.True(wait.IsDelayInvalid);
        Assert.False(editor.Save());

        wait.DelayText = "2";
        wait.DelayUnitIndex = 1; // s
        Assert.False(wait.IsDelayInvalid);
        Assert.Equal("s", wait.DelayUnitCode);

        // 复制延时步骤时保留时长与单位，并分配新的 StepId。
        editor.Select(wait);
        editor.Copy();
        var copied = Assert.IsType<StepEdit>(editor.Plan.Items[2]);
        Assert.NotEqual(wait.StepId, copied.StepId);
        Assert.Equal(("2", 1), (copied.DelayText, copied.DelayUnitIndex));

        Assert.True(editor.Save());
        var savedWait = Assert.IsType<PlanStep>(saved.Plan.Items[1]);
        Assert.Equal((2d, "s"), (savedWait.Delay!.Duration.Number, savedWait.Delay.Unit));

        // 兼容打开旧版 min 单位延时：自动无损换算为秒。
        var legacyFlow = new StepPlan([
            new PlanStep("power"),
            new PlanStep("wait", delay: new(StepParamValue.FromNumber(2), "min")),
            new PlanStep("power", isEnd: true)
        ]);
        var legacyEditor = Open(legacyFlow);
        var legacyWait = Assert.IsType<StepEdit>(legacyEditor.Plan.Items[1]);
        Assert.Equal(("120", 1, "s", false), (legacyWait.DelayText, legacyWait.DelayUnitIndex, legacyWait.DelayUnitCode, legacyWait.IsDelayInvalid));
    }

    [Fact]
    public void HoldAnchor_EnforcesSingleTopLevelInPaletteDragGroupCopyAndReEnablesOnDelete()
    {
        var editor = Open("+P (+L -L)2 -P");
        var loop = (LoopEdit)editor.Plan.Items[1];
        var holdBlock = editor.Blocks.Single(b => b.Code == FlowFunctions.Hold.Code);

        // 顶层可插入保持运行，循环内不可插入。
        Assert.True(holdBlock.CanOpen);
        Assert.True(editor.CanInsertAt(FlowFunctions.Hold, false, new(editor.Plan, 1)));
        Assert.False(editor.CanInsertAt(FlowFunctions.Hold, false, new(loop, 0)));

        // 选中循环内部步骤时，积木栏保持运行按钮自动禁用。
        editor.Select(loop.Items[0]);
        Assert.False(holdBlock.CanOpen);

        // 回到顶层插入保持运行后：HasHold 为真，禁止重复插入、复制、设为循环与拖入循环，允许顶层重排。
        editor.Select(editor.Plan.Items[0]);
        Assert.True(holdBlock.CanOpen);
        editor.Add(FlowFunctions.Hold, isEnd: false);
        var holdStep = Assert.IsType<StepEdit>(editor.Plan.Items[1]);
        Assert.True(holdStep.IsHold);
        Assert.True(editor.HasHold);
        Assert.False(holdBlock.CanOpen);
        Assert.False(editor.CanInsertAt(FlowFunctions.Hold, false, new(editor.Plan, 0)));
        Assert.False(editor.CanGroup);
        Assert.False(editor.CanCopy);

        editor.Group();
        editor.Copy();
        Assert.Equal(1, editor.Plan.AllSteps().Count(s => s.IsHold));
        Assert.False(editor.CanMoveTo([holdStep], new(loop, 0)));
        Assert.True(editor.MoveTo([holdStep], new(editor.Plan, 3)));
        Assert.True(editor.Check());

        // 删除保持运行后，积木栏自动恢复可插入。
        editor.Select(holdStep);
        editor.Delete();
        Assert.False(editor.HasHold);
        Assert.True(holdBlock.CanOpen);
    }

    private static FlowEditorViewModel Open(string shape) => Open(new StepPlan(Parse(shape)));

    private static FlowEditorViewModel Open(StepPlan plan) =>
        new(new("standard.flow", new TestFlow(Guid.CreateVersion7(), "流程", plan), default), next => new("standard.flow", next, default));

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
                else
                {
                    var code = shape[position++] == 'P' ? "power" : "load";
                    items.Add(new PlanStep(code, isEnd: ch == '-'));
                }
            }
            return items;
        }
    }

    private static string Shape(FlowEditorViewModel editor)
    {
        Assert.Equal(editor.Rows.Where(row => row.IsMarked).Select(row => row.Item), editor.Marked);
        return Write(editor.Plan);

        string Write(IItemContainer container) => string.Join(" ", container.Items.Select(item => (item == editor.Marked.FirstOrDefault() ? "[" : "") +
            (item is LoopEdit loop ? $"({Write(loop)}){loop.CountText}" : Token((StepEdit)item)) + (item == editor.Marked.LastOrDefault() ? "]" : "")));

        static string Token(StepEdit step) => (step.IsEnd ? "-" : "+") + (step.FunctionCode == "power" ? "P" : "L");
    }
}
