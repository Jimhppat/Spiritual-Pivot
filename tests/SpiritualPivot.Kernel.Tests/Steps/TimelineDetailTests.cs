using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Desktop.ViewModels.Steps;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>独立运行时间轴详情 ViewModel、节点同步、完整模块参数与绑定流程动作测试。</summary>
public sealed class TimelineDetailTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("SpiritualPivot.TimelineDetail.").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Refresh_BuildsFullModuleParametersFlowPhasesAndClippedNodesAcrossGroups()
    {
        PlanStep plcOn = new("plc"), pOn = new("power"), d1 = new("wait", delay: StepDelay.Default),
            lOn = new("load"), hold = new("hold"), lOff = new("load", true), pOff = new("power", true), plcOff = new("plc", true);
        var flow = new TestFlow(Guid.CreateVersion7(), "标准老化流程", new StepPlan([plcOn, pOn, d1, lOn, hold, lOff, pOff, plcOff]));

        var p1 = new RecipeParameterPack(Guid.CreateVersion7(), "低压工况", new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
        {
            [pOn.StepId] = new Dictionary<string, StepParamValue>
            {
                ["voltage"] = StepParamValue.FromNumber(12),
                ["currentLimit"] = StepParamValue.FromNumber(5),
                ["voltageMin"] = StepParamValue.FromNumber(11.4),
                ["voltageMax"] = StepParamValue.FromNumber(12.6),
                ["currentMin"] = StepParamValue.FromNumber(0),
                ["currentMax"] = StepParamValue.FromNumber(6)
            },
            [lOn.StepId] = new Dictionary<string, StepParamValue>
            {
                ["mode"] = StepParamValue.FromText("CP"),
                ["value"] = StepParamValue.FromNumber(60),
                ["voltageMin"] = StepParamValue.FromNumber(10),
                ["voltageMax"] = StepParamValue.FromNumber(14),
                ["currentMin"] = StepParamValue.FromNumber(1),
                ["currentMax"] = StepParamValue.FromNumber(5.5)
            }
        });
        var p2 = new RecipeParameterPack(Guid.CreateVersion7(), "高压工况", new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
        {
            [pOn.StepId] = new Dictionary<string, StepParamValue> { ["voltage"] = StepParamValue.FromNumber(24) }
        });

        var g1 = new RecipeScheduleGroup(Guid.CreateVersion7(), "预热组",
            [new RecipeStage(p1.Id, StepParamValue.FromNumber(10), "min", RepeatCount: 2)]);
        var g2 = new RecipeScheduleGroup(Guid.CreateVersion7(), "主老化组",
            [new RecipeStage(p2.Id, StepParamValue.FromNumber(15), "min")],
            TotalDuration: new(StepParamValue.FromNumber(40), "min"));

        var timeline = RecipeTimeline.Build(flow, [p1, p2], [g1, g2], totalDuration: new(StepParamValue.FromNumber(90), "min"));
        var vm = new TimelineDetailViewModel();
        vm.Refresh("多组配方", "PSU-X", flow, [p1, p2], timeline, "总时长：1h 30m");

        Assert.Equal(("多组配方 · PSU-X", "标准老化流程", true), (vm.HeaderTitle, vm.FlowName, vm.HasNodes));
        Assert.Equal(8, vm.Nodes.Count);
        Assert.Equal((0, "1 / 8", false, true), (vm.SelectedNodeIndex, vm.PositionBadge, vm.CanSelectPrevious, vm.CanSelectNext));
        Assert.True(vm.Nodes[0].IsSelected);
        Assert.Equal(1, vm.Nodes.Count(n => n.IsSelected));

        // 节点 0：完整 6 项电源参数 + 6 项电子负载参数（含动态单位 W 与全部上下限，不截断）。
        var first = vm.Nodes[0];
        Assert.Equal(("组1 · 预热组", "阶段 #1", "低压工况", "0s → 10m", "10m", ""), (
            first.GroupBadge, first.StageBadge, first.PackName, first.TimeRangeText, first.DurationText, first.StatusBadge));
        Assert.Equal(2, first.ModuleDetails.Count);
        Assert.Equal(
            [("输出电压", "12 V"), ("限流", "5 A"), ("电压下限", "11.4 V"), ("电压上限", "12.6 V"), ("电流下限", "0 A"), ("电流上限", "6 A")],
            first.ModuleDetails[0].Entries.Select(e => (e.Label, e.Value)));
        Assert.Equal(
            [("模式", "恒功率"), ("设定值", "60 W"), ("电压下限", "10 V"), ("电压上限", "14 V"), ("电流下限", "1 A"), ("电流上限", "5.5 A")],
            first.ModuleDetails[1].Entries.Select(e => (e.Label, e.Value)));

        // 绑定流程动作：清晰按 启动 / 驻留 / 收尾 拆分，展示 PLC 吸合/断开、延时 500ms 与保持运行锚点。
        Assert.Equal(["启动", "启动", "启动", "启动", "驻留", "收尾", "收尾", "收尾"], first.FlowActions.Select(a => a.Phase));
        Assert.Equal("吸合 · 主电源接触器", first.FlowActions[0].Summary);
        Assert.Contains("延时 · 500ms", first.FlowActions[2].Summary);
        Assert.True(first.FlowActions[2].IsDelay);
        Assert.Equal("保持运行 · 按时序计时", first.FlowActions[4].Summary);
        Assert.True(first.FlowActions[4].IsHold);
        Assert.Equal("断开 · 主电源接触器", first.FlowActions[7].Summary);

        // 末尾截断节点：标记已截断状态。
        var last = vm.Nodes[^1];
        Assert.Equal(("组2 · 主老化组", "1h 20m → 1h 30m", "10m", true, "已截断"), (
            last.GroupBadge, last.TimeRangeText, last.DurationText, last.IsClipped, last.StatusBadge));
    }

    [Fact]
    public void SelectionNavigationZoomAndRefreshFromEditor_SynchronizeAndClampSafely()
    {
        var flowStore = new TestFlowStore();
        var recipeStore = new BurnInRecipeStore();
        var flowDir = Path.Combine(_root, "Flows");
        var recipeDir = Path.Combine(_root, "Recipes");
        var flow = new TestFlow(Guid.CreateVersion7(), "无驻留循环流程", new StepPlan([
            new PlanStep("power"),
            new PlanLoop(2, [new PlanStep("load"), new PlanStep("load", true)]),
            new PlanStep("power", true)
        ]));
        flowStore.Create(flowDir, "simple", flow);

        var page = new RecipePageViewModel(recipeStore, flowStore, recipeDir, flowDir);
        page.Create("r1", "实时同步配方", "SP-Sync", flow.Id);
        page.Edit(page.Items.Single());
        var editor = page.Editor!;

        var pack = editor.AddPack();
        editor.StepParamCards[0].Setpoints[0].ValueText = "15";
        var s1 = editor.AddStage();
        s1.DurationText = "10";
        var s2 = editor.AddStage();
        s2.DurationText = "20";

        var detail = new TimelineDetailViewModel();
        detail.RefreshFrom(editor);
        Assert.Equal(2, detail.Nodes.Count);
        Assert.Equal("15 V", detail.Nodes[0].ModuleDetails[0].Entries[0].Value);
        // 无 hold 节点时全部动作归入“流程”阶段，且保留循环头行。
        Assert.All(detail.Nodes[0].FlowActions, a => Assert.Equal("流程", a.Phase));
        Assert.Contains(detail.Nodes[0].FlowActions, a => a.IsLoop && a.Summary.Contains("循环 2 次"));

        // 前后导航与互斥选中。
        detail.SelectNext();
        Assert.Equal((1, "2 / 2", true, false), (detail.SelectedNodeIndex, detail.PositionBadge, detail.CanSelectPrevious, detail.CanSelectNext));
        Assert.Equal([false, true], detail.Nodes.Select(n => n.IsSelected));
        detail.SelectPrevious();
        Assert.Equal(0, detail.SelectedNodeIndex);

        // 缩放挡位吸附（1x / 2x / 4x）。
        Assert.True(detail.IsZoom1x);
        detail.SetZoom(2.0);
        Assert.True(detail.IsZoom2x);
        detail.SetZoom(4.0);
        Assert.True(detail.IsZoom4x);
        detail.SetZoom(0.5);
        Assert.True(detail.IsZoom1x);

        // 编辑后删掉第二阶段并刷新：SelectedNodeIndex 自动收敛不越界。
        detail.SelectNode(1);
        editor.SelectSchedule(s2);
        editor.DeleteSchedule();
        detail.RefreshFrom(editor);
        Assert.Equal((0, "1 / 1"), (detail.SelectedNodeIndex, detail.PositionBadge));
        _ = pack;
    }

    [Fact]
    public void EdgeCases_EmptyUnboundInvalidPackAndTruncatedSchedule_HandleGracefully()
    {
        var vm = new TimelineDetailViewModel();
        vm.Refresh("", "", null, [], RecipeTimeline.Build(null, [], []), "");
        Assert.Equal(("未命名配方", "未绑定流程", false, -1, "0 / 0"), (
            vm.HeaderTitle, vm.FlowName, vm.HasNodes, vm.SelectedNodeIndex, vm.PositionBadge));
        vm.SelectNext();
        vm.SelectPrevious();
        Assert.Equal(-1, vm.SelectedNodeIndex);

        // 无效参数包 + 零参数包 + 高频截断。
        var emptyPack = new RecipeParameterPack(Guid.CreateVersion7(), "空参数包");
        var group = new RecipeScheduleGroup(Guid.CreateVersion7(), "高频组",
            [new RecipeStage(emptyPack.Id, StepParamValue.FromNumber(1), "min"),
             new RecipeStage(Guid.Empty, StepParamValue.FromNumber(2), "min")]);
        var capped = RecipeTimeline.Build(null, [emptyPack], [group],
            totalDuration: new(StepParamValue.FromNumber(500), "h"), maxExpandedSegments: 12);

        vm.Refresh("截断配方", "", null, [emptyPack], capped, "总时长：500h");
        Assert.True(capped.IsTruncated);
        Assert.Equal(12, vm.Nodes.Count);
        Assert.Empty(vm.Nodes[0].ModuleDetails);
        Assert.Empty(vm.Nodes[0].FlowActions);
        Assert.Equal((false, "待修正"), (vm.Nodes[1].IsValid, vm.Nodes[1].StatusBadge));
    }
}
