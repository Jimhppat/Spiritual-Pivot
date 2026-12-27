using SpiritualPivot.Application.Analytics;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Products;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Analytics;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using SpiritualPivot.Persistence.Analytics;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>从状态机到产能报表的完整记录流程测试。</summary>
public sealed class ProductionRecordingTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 12, 27);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Recording.");
    private readonly TopologyProject _project;
    private readonly TopologyTree _tree;
    private readonly IReadOnlyList<ChannelTwin> _channels;
    private readonly Guid[] _positions;
    private readonly Guid _group;
    private readonly TestFlow _flow;
    private readonly BurnInRecipe _recipe;
    private readonly GroupRecipePlan _plan;
    private readonly TestLimitSet _limits;
    private readonly ProductSlotBoard _board;
    private readonly ScanSession _session;
    private readonly SqliteProductionStore _store;

    /// <summary>五个产品位各一个条码、一路电源。</summary>
    public ProductionRecordingTests()
    {
        var project = TopologyProject.Create(_directory.FullName, "产线一", new RegularTopologyPlan(new TopologyProfile(false, false, false), [1, 5]));
        var editor = new TopologyEditor(project);
        var cabinet = editor.GetChildren(editor.Root.Id)[0].Id;
        _positions = [.. editor.GetChildren(cabinet).Select(node => node.Id)];
        editor.SetBarcodeCount(_positions, 1);
        editor.SetChannelFunctions(_positions.ToDictionary(id => editor.CreateChannel(id, "电源").Id, _ => ChannelFunction.DcSupply), _ => TestDevices.Easy302);
        _group = editor.CreateGroup(NodeGroupKind.Control, "A组").Id;
        editor.AddToGroup(NodeGroupKind.Control, _group, [cabinet]);
        editor.Save();

        _project = project;
        (_tree, _channels) = (project.SnapshotTree(), project.GetChannels());
        (_flow, _recipe) = CreateRecipe();
        _plan = GroupRecipePlanner.Resolve(new ControlPlanner(project).Resolve(_group), _recipe, _flow, _channels);
        _limits = TestLimitSet.FromStep(_recipe.ParameterPacks[0], _flow.Plan.ParameterSteps().First());
        _board = new(_tree, _channels);
        _session = ScanSession.Create(_tree, _tree.Root.Id);
        foreach (var (index, id) in _positions.Index()) _session.Fill(new(id, 1), $"SN{index}");
        _store = new(Path.Combine(_directory.FullName, "production.db"));
    }

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public async Task CompletedRuns_BecomeTheExpectedReport_OnScreenAndInBothExports()
    {
        // 两件合格，一件防抖后不良，一件故障中止，一件仿真合格。
        var (p0, p1, p2, p3, p4) = (_positions[0], _positions[1], _positions[2], _positions[3], _positions[4]);
        var contexts = _positions.ToDictionary(id => id, id => Start(id, simulated: id == p4));
        foreach (var id in new[] { p0, p1, p4 }) Sample(id, 12, 3);
        foreach (var second in new[] { 3, 4, 5 }) Sample(p2, 13, second);
        Assert.Equal(ProductState.Fail, _board.GetSlot(p2).Product!.State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Append(p2));
        Assert.Empty(await Load());

        foreach (var id in new[] { p0, p1, p2, p4 }) _board.CompleteTest(id, At(60));
        _board.ReportFault(p3, "过温", At(60));
        foreach (var id in _positions) await Append(id);
        await Append(p0);

        var report = await CreateReport();
        var (real, simulated) = (report.Summaries[0], report.Summaries[1]);
        Assert.Equal((false, new ProductionCounts(2, 1, 1)), (real.IsSimulated, real.Summary.Counts));
        Assert.Equal((4, 3, "66.67%"),
            (real.Summary.Counts.Total, real.Summary.Counts.Judged, ProductionText.YieldOf(real.Summary.Counts.Yield)));
        Assert.Equal((true, new ProductionCounts(1, 0, 0)), (simulated.IsSimulated, simulated.Summary.Counts));
        Assert.Equal((24, 23), (real.Summary.Buckets.Count, real.Summary.Buckets.Count(bucket => bucket.Counts.Total == 0)));

        var exporter = new FileProductionReportExporter();
        var csv = Path.Combine(_directory.FullName, "报表.csv");
        await exporter.ExportAsync(report, csv);
        var lines = await File.ReadAllLinesAsync(csv);
        Assert.Contains("测试总数,4", lines);
        Assert.Contains("良率,66.67%", lines);
        var excel = Path.Combine(_directory.FullName, "报表.xlsx");
        await exporter.ExportAsync(report, excel);
        using var book = new ClosedXML.Excel.XLWorkbook(excel);
        Assert.Equal(4, book.Worksheet("汇总").RowsUsed().First(row => row.Cell(1).GetString() == "测试总数").Cell(2).GetDouble());
        Assert.Equal(6, book.Worksheet("明细").LastRowUsed()!.RowNumber());

        Task Append(Guid id) => ProductionRecording.AppendCompletedAsync(contexts[id], _board.GetSlot(id), _store);
    }

    [Fact]
    public async Task Capture_KeepsNamesFromTheStart_AndFaultDoesNotEraseTheFailure()
    {
        var id = _positions[0];
        var context = Start(id);
        Assert.Equal((_tree.Root.Id, "产线一", _group, "A组", "老化配方", "型号X"),
            (context.ProjectId, context.ProjectName, context.ControlGroupId, context.ControlGroupPath, context.RecipeName, context.ProductModel));
        Assert.Equal((_board.GetSlot(id).Product!.RunId, _session.GetNode(id).Path), (context.RecordId, context.PositionPath));

        foreach (var second in new[] { 3, 4, 5 }) Sample(id, 13, second);
        var violation = _board.GetSlot(id).Product!.Violation;
        _board.ReportFault(id, "过温", At(9));
        _board.ReportFault(id, "再次上报", At(10));
        await ProductionRecording.AppendCompletedAsync(context, _board.GetSlot(id), _store);
        _board.ClearFault(id, At(11));
        await ProductionRecording.AppendCompletedAsync(context, _board.GetSlot(id), _store);

        var record = Assert.Single(await Load());
        Assert.Equal((ProductState.Fail, violation, "过温", At(9)), (record.Outcome, record.Violation, record.EndReason, record.EndedAt));
    }

    [Fact]
    public async Task Retest_IsAnotherRecord_AndAbortKeepsItsReason()
    {
        var id = _positions[0];
        var first = Start(id);
        _board.AbortTest(id, "人工停止", At(5));
        await ProductionRecording.AppendCompletedAsync(first, _board.GetSlot(id), _store);
        _board.Unload(id);
        await Assert.ThrowsAsync<ArgumentException>(() => ProductionRecording.AppendCompletedAsync(first, _board.GetSlot(id), _store));

        var second = Start(id, second: 10);
        Sample(id, 12, 11);
        _board.CompleteTest(id, At(20));
        await Assert.ThrowsAsync<ArgumentException>(() => ProductionRecording.AppendCompletedAsync(first, _board.GetSlot(id), _store));
        await ProductionRecording.AppendCompletedAsync(second, _board.GetSlot(id), _store);

        var records = await Load();
        Assert.Equal([(ProductState.Pass, null), (ProductState.Aborted, "人工停止")], records.Select(record => (record.Outcome, record.EndReason)));
        Assert.All(records, record => Assert.Equal(["SN0"], record.Barcodes));
    }

    [Fact]
    public void Capture_RejectsInactiveOrForeignInputs()
    {
        var id = _positions[0];
        var pending = _board.SyncScan(_session, id, At(1));
        Assert.Throws<InvalidOperationException>(() => ProductionRecording.Capture(pending, _tree, _session, _plan, false));
        var started = _board.StartTest(id, _plan, At(2));

        var foreign = TopologyTree.CreateProject("别的", new TopologyProfile(false, false, false));
        var cabinet = foreign.AddNode(foreign.Root.Id, NodeType.Cabinet, "柜体", 1);
        Assert.NotNull(cabinet);
        Assert.Throws<ArgumentException>(() => ProductionRecording.Capture(started, foreign, _session, _plan, false));
        Assert.Throws<ArgumentException>(() => ProductionRecording.Capture(started, foreign, ScanSession.Create(foreign, foreign.Root.Id), _plan, false));
        Assert.Throws<ArgumentException>(() => ProductionRecording.Capture(started, _tree, ScanSession.Create(_tree, _positions[1]), _plan, false));
        var editor = new TopologyEditor(_project);
        editor.SetChildCount(editor.Root.Id, 2);
        var otherCabinet = editor.GetChildren(editor.Root.Id)[1].Id;
        var otherGroup = editor.CreateGroup(NodeGroupKind.Control, "B组");
        editor.AddToGroup(NodeGroupKind.Control, otherGroup.Id, [otherCabinet]);
        editor.Save();
        var otherGroupPlan = GroupRecipePlanner.Resolve(
            new ControlPlanner(_project).Resolve(otherGroup.Id), _recipe, _flow, _project.GetChannels());
        Assert.Throws<ArgumentException>(() => ProductionRecording.Capture(started, _tree, _session, otherGroupPlan, false));
        var ended = _board.AbortTest(id, "停止", At(3));
        Assert.Throws<InvalidOperationException>(() => ProductionRecording.Capture(ended, _tree, _session, _plan, false));
    }

    private ProductionRunContext Start(Guid id, bool simulated = false, int second = 1)
    {
        _board.SyncScan(_session, id, At(second));
        var started = _board.StartTest(id, _plan, At(second), new(TimeSpan.FromSeconds(1), 2));
        return ProductionRecording.Capture(started, _tree, _session, _plan, simulated);
    }

    private void Sample(Guid id, double volts, int second) => _board.ApplySample(
        new(_channels.Single(channel => channel.NodeId == id).Id, At(second), true, new Dictionary<Quantity, double> { [Quantity.Voltage] = volts }), _limits);

    private Task<IReadOnlyList<ProductionRecord>> Load() => _store.QueryAsync(new(_tree.Root.Id, T0, T0.AddDays(1), null));

    private async Task<ProductionReport> CreateReport() =>
        ProductionReport.Create(new(Day, Day, _tree.Root.Id), await Load(), TimeZoneInfo.Utc);

    private static DateTimeOffset At(int second) => T0.AddSeconds(second);

    private static (TestFlow Flow, BurnInRecipe Recipe) CreateRecipe()
    {
        var flow = new TestFlow(Guid.CreateVersion7(), "流程", new StepPlan(
            [new PlanStep(FlowFunctions.Power.Code, false), new PlanStep(FlowFunctions.Hold.Code, false), new PlanStep(FlowFunctions.Power.Code, true)]));
        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1", flow.Plan.ParameterSteps().ToDictionary(step => step.StepId,
            static _ => (IReadOnlyDictionary<string, StepParamValue>)new Dictionary<string, StepParamValue>
            {
                [StepParameters.VoltageMinKey] = StepParamValue.FromNumber(11.4),
                [StepParameters.VoltageMaxKey] = StepParamValue.FromNumber(12.6)
            }));
        return (flow, new BurnInRecipe("老化配方", "型号X")
        {
            FlowId = flow.Id,
            ParameterPacks = [pack],
            ScheduleGroups = [new(Guid.CreateVersion7(), "组1", [new RecipeStage(pack.Id, StepParamValue.FromNumber(10), "min")])]
        });
    }
}
