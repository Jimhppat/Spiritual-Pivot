using SpiritualPivot.Desktop.ViewModels.Steps;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>P 开机，L 拉载，C 充电，D 放电，R 复位；方括号为选中。</summary>
public sealed class StepEditorTests
{
    private readonly List<BurnInRecipe> _saved = [];

    [Fact]
    public void Palette_ShowsBuiltInKernelBlocks_AndFollowsInsertPositionAndExclusion()
    {
        var editor = Open("+P -P");
        Assert.Equal(FlowFunctions.All.Select(item => item.Code), editor.Blocks.Select(item => item.Code));
        var power = Block(editor, FlowFunctions.Power);
        var load = Block(editor, FlowFunctions.Load);
        var charge = Block(editor, FlowFunctions.Charge);
        var discharge = Block(editor, FlowFunctions.Discharge);

        Assert.Equal("[+P] -P", Shape(editor));
        Assert.Equal((false, true), (power.CanOpen, power.CanClose));
        Assert.Equal((true, false), (load.CanOpen, load.CanClose));

        editor.Select(editor.Rows[1].Item);
        Assert.Equal((true, false), (power.CanOpen, power.CanClose));

        // 开启充电后，放电按钮实时禁用，停止充电后恢复可用。
        editor.Select(editor.Rows[0].Item);
        editor.Add(FlowFunctions.Charge, isEnd: false);
        Assert.Equal("+P [+C] -P", Shape(editor));
        Assert.Equal((false, true, false, false), (charge.CanOpen, charge.CanClose, discharge.CanOpen, discharge.CanClose));

        editor.Add(FlowFunctions.Charge, isEnd: true);
        Assert.Equal("+P +C [-C] -P", Shape(editor));
        Assert.Equal((true, false, true, false), (charge.CanOpen, charge.CanClose, discharge.CanOpen, discharge.CanClose));
        Assert.Empty(Problems(editor));
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public void Lanes_ShowEachPair_AndHighlightTheSelectedOne()
    {
        var editor = Open("+P +L -P +P -L -P");
        Assert.Equal(["开机", "拉载"], editor.Lanes.Select(item => item.Name));
        Assert.Equal(["S.", "TS", "ET", "ST", "TE", "E."], Lanes(editor));
        editor.Select(editor.Rows[1].Item);
        Assert.Equal([4], editor.Rows.Index().Where(item => item.Item.IsPartner).Select(item => item.Index));
        Assert.Equal(["..", ".x", ".x", ".x", ".x", ".."], Linked(editor));

        editor.Select(editor.Rows[2].Item);
        Assert.Equal(["x.", "x.", "x.", "..", "..", ".."], Linked(editor));

        editor = Open("R +P (-P R +P)3 -P");
        Assert.Equal(["开机"], editor.Lanes.Select(item => item.Name));
        Assert.Equal([".", "S", "T", "E", ".", "S", "E"], Lanes(editor));
        Assert.Equal(["1", "2", "", "3", "4", "5", "6"], editor.Rows.Select(row => row.Number));
        Assert.Equal([0, 0, 1, 1, 1, 1, 0], editor.Rows.Select(row => row.Depth));
    }

    [Fact]
    public void StructureCommands_WorkOnNeighbours()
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
    }

    [Fact]
    public void UnknownFunctionCodes_AreDisplayed_BlockSaving_AndSaveOnceDeleted()
    {
        var editor = Open(new StepPlan([new PlanStep("legacy_fan"), new PlanStep("power"), new PlanStep("power", true)]));
        var steps = editor.Rows.Select(row => (StepEdit)row.Item).ToArray();
        Assert.Equal((true, "legacy_fan"), (steps[0].IsUnknown, steps[0].DisplayName));
        Assert.Equal((false, "开机"), (steps[1].IsUnknown, steps[1].DisplayName));
        Assert.Equal(["不支持的功能“legacy_fan”"], Problems(editor));
        Assert.Equal(["开机"], editor.Lanes.Select(item => item.Name));
        Assert.False(editor.Save());

        editor.Select(steps[0]);
        editor.Delete();
        Assert.True(editor.Save());
    }

    [Fact]
    public void Save_WritesKernelCodes_AndChecksRecipeNames()
    {
        var editor = Open("+P (R)2 -P");
        editor.ProductName = " ";
        Assert.False(editor.Save());
        Assert.Equal("产品名称不能为空或纯空白。", editor.Message);
        editor.ProductName = "产品乙";
        Assert.True(editor.Save());
        Assert.Equal((false, "已保存"), (editor.IsDirty, editor.Message));

        var plan = _saved.Single().Plan!;
        var (first, loop, last) = ((PlanStep)plan.Items[0], (PlanLoop)plan.Items[1], (PlanStep)plan.Items[2]);
        Assert.Equal(("power", false), (first.FunctionCode, first.IsEnd));
        Assert.Equal(("power", true), (last.FunctionCode, last.IsEnd));
        Assert.Equal((2, "reset"), (loop.Count, ((PlanStep)loop.Items[0]).FunctionCode));

        editor = Open();
        editor.Name = "只有名称";
        Assert.True(editor.Save());
        Assert.Null(_saved[^1].Plan);
    }

    private StepEditorViewModel Open(string shape = "") => Open(shape.Length == 0 ? null : new StepPlan(Parse(shape)));

    private StepEditorViewModel Open(StepPlan? plan)
    {
        var editor = new StepEditorViewModel(new("x.burnin", new("配方", "产品") { Plan = plan }, default), next =>
        {
            _saved.Add(next);
            return new("x.burnin", next, default);
        });
        Assert.False(editor.IsDirty);
        return editor;
    }

    private static FlowBlockOption Block(StepEditorViewModel editor, FlowFunction function) =>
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

    private static string[] Problems(StepEditorViewModel editor) => [.. editor.Rows.Select(row => row.Problem).Where(text => text.Length > 0)];
    private static string[] Lanes(StepEditorViewModel editor) => [.. editor.Rows.Select(row => string.Concat(row.Cells.Select(cell => ".STE"[(int)cell.Shape])))];
    private static string[] Linked(StepEditorViewModel editor) => [.. editor.Rows.Select(row => string.Concat(row.Cells.Select(cell => cell.IsLinked ? 'x' : '.')))];
}
