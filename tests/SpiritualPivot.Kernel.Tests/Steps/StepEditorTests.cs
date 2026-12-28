using SpiritualPivot.Desktop.ViewModels.Steps;
using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>P 上电/下电，L 拉载/卸载；方括号为选中。</summary>
public sealed class StepEditorTests
{
    private readonly List<TestFlow> _saved = [];

    [Fact]
    public void Palette_GroupsBuiltInBlocksByCategory_AndFollowsSelection()
    {
        var editor = Open("+P -P");
        Assert.Equal(["电源", "电子负载", "PLC", "流程控制"], editor.BlockGroups.Select(group => group.Category));
        Assert.Equal(["power"], editor.BlockGroups[0].Blocks.Select(item => item.Code));
        Assert.Equal(["load"], editor.BlockGroups[1].Blocks.Select(item => item.Code));
        Assert.Equal(["plc"], editor.BlockGroups[2].Blocks.Select(item => item.Code));
        Assert.Equal(["wait", "hold"], editor.BlockGroups[3].Blocks.Select(item => item.Code));

        var power = Block(editor, FlowFunctions.Power);
        var load = Block(editor, FlowFunctions.Load);
        var plc = Block(editor, FlowFunctions.Plc);
        var wait = Block(editor, FlowFunctions.Wait);
        var hold = Block(editor, FlowFunctions.Hold);
        Assert.Equal("[+P] -P", Shape(editor));
        Assert.Equal((false, true), (power.CanOpen, power.CanClose));
        Assert.Equal((true, false), (load.CanOpen, load.CanClose));
        Assert.Equal((true, false), (plc.CanOpen, plc.CanClose));
        Assert.Equal((true, false), (wait.CanOpen, wait.CanClose));
        Assert.Equal((true, false), (hold.CanOpen, hold.CanClose));

        editor.Select(editor.Rows[1].Item);
        Assert.Equal((true, false), (power.CanOpen, power.CanClose));

        editor.Select(editor.Rows[0].Item);
        editor.Add(FlowFunctions.Load, isEnd: false);
        Assert.Equal("+P [+L] -P", Shape(editor));
        Assert.Equal((false, true), (load.CanOpen, load.CanClose));

        editor.Add(FlowFunctions.Load, isEnd: true);
        Assert.Equal("+P +L [-L] -P", Shape(editor));
        Assert.Empty(Problems(editor));
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public void Lanes_ShowEachPair_AndHighlightTheSelectedOne()
    {
        var editor = Open("+P +L -P +P -L -P");
        Assert.Equal(["上电", "拉载"], editor.Lanes.Select(item => item.Name));
        Assert.Equal(["S.", "TS", "ET", "ST", "TE", "E."], Lanes(editor));
        editor.Select(editor.Rows[1].Item);
        Assert.Equal([4], editor.Rows.Index().Where(item => item.Item.IsPartner).Select(item => item.Index));
        Assert.Equal(["..", ".x", ".x", ".x", ".x", ".."], Linked(editor));

        editor.Select(editor.Rows[2].Item);
        Assert.Equal(["x.", "x.", "x.", "..", "..", ".."], Linked(editor));

        editor = Open("+P (-P +L -L +P)3 -P");
        Assert.Equal(["上电", "拉载"], editor.Lanes.Select(item => item.Name));
        Assert.Equal(["S.", "T.", "E.", ".S", ".E", "S.", "E."], Lanes(editor));
        Assert.Equal(["1", "", "2", "3", "4", "5", "6"], editor.Rows.Select(row => row.Number));
        Assert.Equal([0, 1, 1, 1, 1, 1, 0], editor.Rows.Select(row => row.Depth));
    }

    [Fact]
    public void StructureCommands_WorkOnNeighbours_AndCopyAssignsFreshStepIds()
    {
        var editor = Open("+P +L -L -P");
        editor.Select(editor.Rows[1].Item);
        editor.Select(editor.Rows[2].Item, extend: true);
        Assert.Equal("+P [+L -L] -P", Shape(editor));
        editor.Group();
        Assert.Equal("+P [(+L -L)2] -P", Shape(editor));
        Assert.Empty(Problems(editor));
        editor.Move(-1);
        Assert.Equal("[(+L -L)2] +P -P", Shape(editor));
        Assert.False(editor.CanMoveUp);
        editor.Copy();
        // 复制后的所有步骤必须拥有新的唯一 StepId，避免与原步骤冲突。
        var allIds = editor.Plan.AllSteps().Select(step => step.StepId).ToArray();
        Assert.Equal(allIds.Length, allIds.Distinct().Count());
        ((LoopEdit)editor.Marked[0]).CountText = "5";
        Assert.Equal("(+L -L)2 [(+L -L)5] +P -P", Shape(editor));
        editor.Ungroup();
        Assert.Equal("(+L -L)2 [+L -L] +P -P", Shape(editor));
        editor.Move(1);
        Assert.Equal("(+L -L)2 +P [+L -L] -P", Shape(editor));
        editor.Select(editor.Rows[3].Item, extend: true);
        Assert.Equal("(+L -L)2 [+P +L] -L -P", Shape(editor));
        editor.Select(editor.Rows[1].Item, extend: true);
        Assert.Equal("([+L] -L)2 +P +L -L -P", Shape(editor));
        editor.Delete();
        Assert.Equal("([-L])2 +P +L -L -P", Shape(editor));
        editor.Delete();
        Assert.Equal("[+P] +L -L -P", Shape(editor));
    }

    [Fact]
    public void Problems_AppearOnRows_AndFillPairsClosesUnfinished()
    {
        var editor = Open("(+P +L -L -P)4");
        var rows = editor.Rows;
        var loop = (LoopEdit)rows[0].Item;
        loop.CountText = "x";
        Assert.Equal((true, "循环次数应为正整数"), (loop.IsInvalid, rows[0].Problem));
        loop.CountText = " 4 ";
        Assert.Empty(Problems(editor));
        Assert.Same(rows, editor.Rows);
        loop.CountText = "4";

        editor.Select(editor.Rows[3].Item);
        editor.Delete();
        Assert.Equal(["循环里“拉载”后没有“卸载”，第二遍会重复", "缺少“卸载”"], Problems(editor));
        Assert.False(editor.Save());
        Assert.Equal("有 2 处问题，没有保存", editor.Message);

        Assert.True(editor.CanFillPairs);
        editor.FillPairs();
        Assert.Equal("(+P +L -P [-L])4", Shape(editor));
        Assert.Empty(Problems(editor));
        Assert.False(editor.CanFillPairs);

        editor = Open("+P +L");
        editor.FillPairs();
        Assert.Equal("+P +L -L [-P]", Shape(editor));

        var plcEditor = Open(new StepPlan([new PlanStep("plc")]));
        Assert.Equal(["主电源接触器"], plcEditor.Lanes.Select(item => item.Name));
        Assert.Equal((true, true), (Block(plcEditor, FlowFunctions.Plc).CanOpen, Block(plcEditor, FlowFunctions.Plc).CanClose));
        plcEditor.FillPairs();
        Assert.Empty(Problems(plcEditor));
        Assert.Equal([("plc", false), ("plc", true)], plcEditor.Plan.AllSteps().Select(s => (s.FunctionCode, s.IsEnd)));
    }

    [Fact]
    public void TypedPlcBlocks_SmartPickAvailableContactor_SeparateLanes_AndFillPairsInLifoOrder()
    {
        var editor = Open();
        editor.Add(FlowFunctions.Plc, isEnd: false);
        var first = (StepEdit)editor.Rows[0].Item;
        Assert.Equal("main_power", first.ContactorCode);

        // 主电源接触器已开启时，再次添加吸合自动选择下一个空闲类型。
        editor.Add(FlowFunctions.Plc, isEnd: false);
        var second = (StepEdit)editor.Rows[1].Item;
        Assert.Equal("load_output", second.ContactorCode);
        Assert.Equal(["主电源接触器", "负载输出接触器"], editor.Lanes.Select(item => item.Name));

        // 切换接触器类型立即刷新轨道与问题列表。
        second.ContactorIndex = 2;
        Assert.Equal("input_switch", second.ContactorCode);
        Assert.Equal(["主电源接触器", "输入切换接触器"], editor.Lanes.Select(item => item.Name));

        // 补全配对按 LIFO 顺序闭合两个不同类型的接触器。
        editor.FillPairs();
        Assert.Empty(Problems(editor));
        Assert.Equal(
            [
                ("plc", false, "main_power"),
                ("plc", false, "input_switch"),
                ("plc", true, "input_switch"),
                ("plc", true, "main_power")
            ],
            editor.Plan.AllSteps().Select(s => (s.FunctionCode, s.IsEnd, s.ContactorCode)));
    }

    [Fact]
    public void UnknownFunctionCodes_AreDisplayed_BlockSaving_AndSaveOnceDeleted()
    {
        var editor = Open(new StepPlan([new PlanStep("legacy_fan"), new PlanStep("power"), new PlanStep("power", true)]));
        var steps = editor.Rows.Select(row => (StepEdit)row.Item).ToArray();
        Assert.Equal((true, "legacy_fan"), (steps[0].IsUnknown, steps[0].DisplayName));
        Assert.Equal((false, "上电"), (steps[1].IsUnknown, steps[1].DisplayName));
        Assert.Equal(["不支持的功能“legacy_fan”"], Problems(editor));
        Assert.Equal(["上电"], editor.Lanes.Select(item => item.Name));
        Assert.False(editor.Save());

        editor.Select(steps[0]);
        editor.Delete();
        Assert.True(editor.Save());
    }

    [Fact]
    public void UnknownDelayUnitAndUnknownContactor_ArePreservedWithNegativeIndexAndFlagged()
    {
        var editor = Open(new StepPlan([
            new PlanStep("wait", delay: new(StepParamValue.FromNumber(5), "days")),
            new PlanStep("plc", false, contactor: "custom_xyz")
        ]));
        var waitStep = (StepEdit)editor.Rows[0].Item;
        var plcStep = (StepEdit)editor.Rows[1].Item;

        Assert.Equal((-1, "days", true), (waitStep.DelayUnitIndex, waitStep.DelayUnitCode, waitStep.IsDelayInvalid));
        Assert.Equal((-1, "custom_xyz", "custom_xyz"), (plcStep.ContactorIndex, plcStep.ContactorCode, plcStep.LaneLabel));
        Assert.Contains(Problems(editor), text => text.Contains("days"));
        Assert.Contains(Problems(editor), text => text.Contains("custom_xyz"));
        Assert.False(editor.Save());
    }

    [Fact]
    public void InsertAtRejectsNonPairClosingStep_AndMoveToRenotifiesRestoredLead()
    {
        var editor = Open("+P +L -L -P");
        editor.InsertAt(FlowFunctions.Wait, isEnd: true, new(editor.Plan, 0));
        editor.InsertAt(FlowFunctions.Hold, isEnd: true, new(editor.Plan, 0));
        Assert.Equal(4, editor.Rows.Count);

        // 反向连选 [+L, -L] 使 _lead 为第一项 +L，移动后需还原 _lead 并再次通知 SelectedRow。
        var loadOn = editor.Rows[1].Item;
        var loadOff = editor.Rows[2].Item;
        editor.Select(loadOff);
        editor.Select(loadOn, extend: true);
        Assert.Same(loadOn, editor.SelectedRow!.Item);

        var selectedRowNotifications = new List<ItemEdit?>();
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FlowEditorViewModel.SelectedRow))
                selectedRowNotifications.Add(editor.SelectedRow?.Item);
        };

        Assert.True(editor.MoveTo(editor.Marked, new(editor.Plan, 0)));
        Assert.Same(loadOn, editor.SelectedRow!.Item);
        Assert.Same(loadOn, selectedRowNotifications[^1]);
    }

    [Fact]
    public void Save_WritesKernelCodes_AndChecksFlowName()
    {
        var editor = Open("+P (+L -L)2 -P");
        editor.Name = " ";
        Assert.False(editor.Save());
        Assert.Equal("流程名称不能为空或纯空白。", editor.Message);
        editor.Name = "标准老化流程";
        Assert.True(editor.Save());
        Assert.Equal((false, "已保存"), (editor.IsDirty, editor.Message));

        var plan = _saved.Single().Plan;
        var (first, loop, last) = ((PlanStep)plan.Items[0], (PlanLoop)plan.Items[1], (PlanStep)plan.Items[2]);
        Assert.Equal(("power", false), (first.FunctionCode, first.IsEnd));
        Assert.Equal(("power", true), (last.FunctionCode, last.IsEnd));
        Assert.Equal((2, "load"), (loop.Count, ((PlanStep)loop.Items[0]).FunctionCode));

        editor = Open();
        editor.Name = "空流程";
        Assert.True(editor.Save());
        Assert.Empty(_saved[^1].Plan.Items);
    }

    private FlowEditorViewModel Open(string shape = "") => Open(new StepPlan(shape.Length == 0 ? [] : Parse(shape)));

    private FlowEditorViewModel Open(StepPlan plan)
    {
        var flow = new TestFlow(Guid.CreateVersion7(), "测试流程", plan);
        var editor = new FlowEditorViewModel(new("x.flow", flow, default), next =>
        {
            _saved.Add(next);
            return new("x.flow", next, default);
        });
        Assert.False(editor.IsDirty);
        return editor;
    }

    private static FlowBlockOption Block(FlowEditorViewModel editor, FlowFunction function) =>
        editor.Blocks.Single(item => item.Code == function.Code);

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

    private static string[] Problems(FlowEditorViewModel editor) => [.. editor.Rows.Select(row => row.Problem).Where(text => text.Length > 0)];
    private static string[] Lanes(FlowEditorViewModel editor) => [.. editor.Rows.Select(row => string.Concat(row.Cells.Select(cell => ".STE"[(int)cell.Shape])))];
    private static string[] Linked(FlowEditorViewModel editor) => [.. editor.Rows.Select(row => string.Concat(row.Cells.Select(cell => cell.IsLinked ? 'x' : '.')))];
}
