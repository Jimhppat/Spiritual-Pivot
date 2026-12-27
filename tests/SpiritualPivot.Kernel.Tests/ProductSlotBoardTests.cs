using System.Diagnostics;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Products;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>多产品位的扫码同步、通道判定与隔离测试。</summary>
public sealed class ProductSlotBoardTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SpiritualPivot.ProductBoard.");
    private readonly TopologyTree _tree;
    private readonly IReadOnlyList<ChannelTwin> _channels;
    private readonly Guid _cabinet;
    private readonly Guid _cabinetChannel;
    private readonly Guid[] _positions;
    private readonly GroupRecipePlan _plan;
    private readonly GroupRecipePlan _blocked;
    private readonly TestLimitSet _power;
    private readonly TestLimitSet _load;
    private readonly ProductSlotBoard _board;

    /// <summary>五个产品位，前四个各两个条码，每位一路电源一路负载。</summary>
    public ProductSlotBoardTests()
    {
        var project = TopologyProject.Create(_directory.FullName, "产品", new RegularTopologyPlan(new TopologyProfile(false, false, false), [1, 5]));
        var editor = new TopologyEditor(project);
        _cabinet = editor.GetChildren(editor.Root.Id)[0].Id;
        _positions = [.. editor.GetChildren(_cabinet).Select(node => node.Id)];
        editor.SetBarcodeCount(_positions[..4], 2);
        var functions = new Dictionary<Guid, ChannelFunction>();
        foreach (var id in _positions)
        {
            functions[editor.CreateChannel(id, "电源").Id] = ChannelFunction.DcSupply;
            functions[editor.CreateChannel(id, "负载").Id] = ChannelFunction.Load;
        }
        _cabinetChannel = editor.CreateChannel(_cabinet, "公共").Id;
        functions[_cabinetChannel] = ChannelFunction.DcSupply;
        editor.SetChannelFunctions(functions, _ => TestDevices.Easy302);
        var group = editor.CreateGroup(NodeGroupKind.Control, "A组");
        editor.AddToGroup(NodeGroupKind.Control, group.Id, [_cabinet]);
        editor.Save();

        (_tree, _channels) = (project.SnapshotTree(), project.GetChannels());
        var (flow, recipe) = CreateRecipe();
        var control = new ControlPlanner(project).Resolve(group.Id);
        _plan = GroupRecipePlanner.Resolve(control, recipe, flow, _channels);
        _blocked = GroupRecipePlanner.Resolve(control, recipe, null, _channels);
        var steps = flow.Plan.ParameterSteps();
        _power = TestLimitSet.FromStep(recipe.ParameterPacks[0], steps.Single(step => step.FunctionCode == FlowFunctions.Power.Code));
        _load = TestLimitSet.FromStep(recipe.ParameterPacks[0], steps.Single(step => step.FunctionCode == FlowFunctions.Load.Code));
        _board = new(_tree, _channels);
    }

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void FourPositions_EndWithTheirOwnVerdicts_AndUnloadClean()
    {
        var (a, b, c, d) = (_positions[0], _positions[1], _positions[2], _positions[3]);
        foreach (var id in _positions[..4]) StartScanned(id);

        _board.ApplySample(Power(a, 12, 3), _power);
        _board.ApplySample(Power(b, 13, 3), _power);
        Check(b, ProductPositionState.Testing, ProductState.Testing);
        _board.ApplySample(Power(b, 13, 4), _power, "满载");
        _board.ReportFault(c, "过温", At(4));
        Check(a, ProductPositionState.Testing, ProductState.Testing);
        Check(b, ProductPositionState.Testing, ProductState.Fail);
        Check(c, ProductPositionState.Fault, ProductState.Aborted);
        Check(d, ProductPositionState.Testing, ProductState.Testing);

        var violation = _board.GetSlot(b).Product!.Violation;
        Assert.Throws<InvalidOperationException>(() => _board.Unload(b));
        _board.ApplySample(Power(b, 12, 5), _power);
        Assert.Equal((violation, 13d, "满载"), (_board.GetSlot(b).Product!.Violation, violation!.MeasuredValue, violation.StageName));

        foreach (var id in new[] { a, b, d }) _board.CompleteTest(id, At(9));
        var faulted = _board.GetSlot(c);
        Assert.Throws<InvalidOperationException>(() => _board.CompleteTest(c, At(9)));
        Assert.Throws<InvalidOperationException>(() => _board.AbortTest(c, "停止", At(9)));
        Assert.Same(faulted, _board.GetSlot(c));
        Check(a, ProductPositionState.Completed, ProductState.Pass);
        Check(b, ProductPositionState.Completed, ProductState.Fail);
        Check(d, ProductPositionState.Completed, ProductState.Aborted);

        _board.ClearFault(c, At(10));
        Check(c, ProductPositionState.Completed, ProductState.Aborted);
        Assert.Equal("过温", _board.GetSlot(c).Product!.EndReason);
        foreach (var id in _positions[..4]) Assert.Equal(ProductSlot.Empty(id), _board.Unload(id));
    }

    [Fact]
    public void Standby_AlwaysMirrorsTheCommittedScan()
    {
        var id = _positions[0];
        var session = NewSession();
        Assert.Equal(ProductPositionState.Idle, _board.SyncScan(session, id, At(0)).State);
        session.Fill(new(id, 1), "A1");
        Assert.Equal(ProductPositionState.Idle, _board.SyncScan(session, id, At(0)).State);
        session.Fill(new(id, 2), "A2");
        var loaded = _board.SyncScan(session, id, At(1));
        Assert.Equal((ProductPositionState.Standby, At(1)), (loaded.State, loaded.Product!.LoadedAt));
        Assert.Equal(["A1", "A2"], loaded.Product.Barcodes);
        Assert.Same(loaded, _board.SyncScan(session, id, At(2)));

        // 新会话扫了另一件产品，直接换成新的。
        var replaced = _board.SyncScan(Scanned(id, "B1", "B2"), id, At(3));
        Assert.Equal((ProductPositionState.Standby, At(3)), (replaced.State, replaced.Product!.LoadedAt));
        Assert.Equal(["B1", "B2"], replaced.Product.Barcodes);

        var partial = NewSession();
        partial.Fill(new(id, 1), "C1");
        Assert.Equal(ProductPositionState.Idle, _board.SyncScan(partial, id, At(4)).State);
        _board.SyncScan(session, id, At(5));
        session.ClearNode(id);
        Assert.Null(_board.SyncScan(session, id, At(6)).Product);
    }

    [Fact]
    public void ActiveCompletedAndFaultedProducts_AreProtectedFromScans_AndNeverReloadThemselves()
    {
        var id = _positions[0];
        StartScanned(id);
        var other = Scanned(id, "NEW1", "NEW2");

        Unchanged();
        _board.ApplySample(Power(id, 13, 3), _power);
        Unchanged();
        _board.ApplySample(Power(id, 13, 4), _power);
        Unchanged();
        _board.CompleteTest(id, At(4));
        Unchanged();
        _board.ReportFault(id, "过温", At(5));
        Unchanged();
        _board.ClearFault(id, At(6));
        Assert.Equal(ProductPositionState.Idle, _board.Unload(id).State);
        Assert.Equal(["NEW1", "NEW2"], _board.SyncScan(other, id, At(7)).Product!.Barcodes);

        void Unchanged()
        {
            var before = _board.GetSlot(id);
            Assert.Same(before, _board.SyncScan(other, id, At(8)));
            Assert.Same(before, _board.SyncScan(NewSession(), id, At(8)));
        }
    }

    [Fact]
    public void ScanFromWrongProjectNodeOrConfiguration_IsRejected()
    {
        var id = _positions[0];
        var foreign = TopologyTree.CreateProject("别的", new TopologyProfile(false, false, false));
        foreign.AddNode(foreign.Root.Id, NodeType.Cabinet, "柜体", 1);
        Assert.Throws<ArgumentException>(() => _board.SyncScan(ScanSession.Create(foreign, foreign.Root.Id), id, At(1)));
        Assert.Throws<ArgumentException>(() => _board.SyncScan(ScanSession.Create(_tree, _positions[1]), id, At(1)));
        Assert.Throws<ArgumentException>(() => _board.SyncScan(NewSession(), _cabinet, At(1)));

        var changed = _tree.Clone();
        changed.SetBarcodeCount(id, 3);
        changed.SetBarcodeCount(_positions[4], 1);
        var mismatched = ScanSession.Create(changed, changed.Root.Id);
        Assert.Throws<ArgumentException>(() => _board.SyncScan(mismatched, id, At(1)));
        Assert.Throws<ArgumentException>(() => _board.SyncScan(mismatched, _positions[4], At(1)));
        Assert.Equal(ProductPositionState.Idle, _board.SyncScan(NewSession(), _positions[4], At(1)).State);
        Assert.All(_board.Snapshot().Values, slot => Assert.Equal(ProductPositionState.Idle, slot.State));
    }

    [Fact]
    public void Sample_IsJudgedOnlyByLimitsOfTheSameFunction_OnItsOwnPosition()
    {
        var id = _positions[0];
        StartScanned(id);
        StartScanned(_positions[1]);
        var before = _board.GetSlot(id);

        // 负载 5 V 对负载合格，不能拿电源的范围去判。
        Assert.Throws<ArgumentException>(() => _board.ApplySample(Load(id, 5, 3), _power));
        Assert.Throws<ArgumentException>(() => _board.ApplySample(Power(id, 12, 3), _load));
        Assert.Throws<ArgumentException>(() => _board.ApplySample(Sample(_cabinetChannel, 99, 3), _power));
        Assert.Throws<ArgumentException>(() => _board.ApplySample(Sample(Guid.CreateVersion7(), 99, 3), _power));
        Assert.Throws<ArgumentException>(() => _board.ApplySample(Power(id, double.NaN, 3), _power));
        Assert.Same(before, _board.GetSlot(id));

        Assert.Equal(ProductState.Testing, _board.ApplySample(Load(id, 5, 3), _load).Product!.State);
        Assert.Equal(ProductState.Testing, _board.ApplySample(Power(id, 12, 3), _power).Product!.State);
        Assert.Equal(ProductState.Testing, _board.ApplySample(Load(id, 7, 4), _load).Product!.State);
        Assert.Equal(ProductState.Fail, _board.ApplySample(Load(id, 7, 5), _load).Product!.State);
        Check(_positions[1], ProductPositionState.Testing, ProductState.Testing);
    }

    [Fact]
    public void StartTest_RequiresAReadyRecipe_AndCapturesItsName()
    {
        var id = _positions[0];
        Assert.Throws<InvalidOperationException>(() => _board.StartTest(id, _plan, At(1)));
        _board.SyncScan(Scanned(id, "A1", "A2"), id, At(1));

        Assert.Equal(_blocked.BlockingReason, Assert.Throws<InvalidOperationException>(() => _board.StartTest(id, _blocked, At(2))).Message);
        Check(id, ProductPositionState.Standby, ProductState.Pending);
        Assert.Equal("老化配方", _board.StartTest(id, _plan, At(2)).Product!.RecipeName);
        Assert.Equal(ProductState.Aborted, _board.AbortTest(id, "人工停止", At(3)).Product!.State);
    }

    [Fact]
    public void SavedSettings_ReachTheRun_AndLaterChangesDoNotAffectIt()
    {
        var file = Path.Combine(_directory.FullName, "设置", "settings.json");
        var settings = new StartupSettings(file);
        settings.Save(_directory.FullName, null, _directory.FullName, null, new(TimeSpan.FromSeconds(60), 2));
        var loaded = new StartupSettings(file);
        loaded.Load();
        foreach (var id in _positions[..2]) _board.SyncScan(Scanned(id, $"{id:N}-1", $"{id:N}-2"), id, At(1));

        var first = _board.StartTest(_positions[0], _plan, At(2), loaded.DebouncePolicy);
        loaded.Save(_directory.FullName, null, _directory.FullName, null, new(TimeSpan.FromSeconds(60), 1));
        _board.StartTest(_positions[1], _plan, At(2), loaded.DebouncePolicy);
        Assert.Equal(new FailDebouncePolicy(TimeSpan.FromSeconds(60), 2), first.Product!.DebouncePolicy);

        foreach (var minute in new[] { 3, 4 })
            foreach (var id in _positions[..2]) _board.ApplySample(Power(id, 13, minute), _power);
        Check(_positions[0], ProductPositionState.Testing, ProductState.Testing);
        Check(_positions[1], ProductPositionState.Testing, ProductState.Fail);
        Assert.Equal(FailDebouncePolicy.Default, StartDefault().Product!.DebouncePolicy);

        ProductSlot StartDefault()
        {
            _board.SyncScan(Scanned(_positions[2], "D1", "D2"), _positions[2], At(1));
            return _board.StartTest(_positions[2], _plan, At(2));
        }
    }

    [Fact]
    public void Snapshot_DoesNotFollowLaterChanges_AndANewBoardStartsEmpty()
    {
        var id = _positions[0];
        var before = _board.Snapshot();
        StartScanned(id);

        Assert.Equal((5, ProductPositionState.Idle), (before.Count, before[id].State));
        Assert.Equal(ProductPositionState.Testing, _board.Snapshot()[id].State);
        Assert.All(new ProductSlotBoard(_tree, _channels).Snapshot().Values, slot => Assert.Null(slot.Product));
        Assert.Throws<ArgumentException>(() => _board.GetSlot(Guid.CreateVersion7()));
    }

    [Fact]
    public void Diagnostics_RecordTransitionsOnce_WithoutBarcodes()
    {
        var id = _positions[0];
        var log = new Log($"{id:D}");
        Trace.Listeners.Add(log);
        try
        {
            StartScanned(id);
            for (var i = 0; i < 5; i++) _board.ApplySample(Power(id, 12, 3 + i), _power);
            for (var i = 0; i < 5; i++) _board.ApplySample(Power(id, 13, 10 + i), _power, "满载");
            _board.ReportFault(id, "过温", At(20));
        }
        finally { Trace.Listeners.Remove(log); }

        Assert.Equal(4, log.Lines.Count);
        Assert.Contains("Testing/Testing → Testing/Fail", log.Lines[2]);
        Assert.Contains("满载", log.Lines[2]);
        Assert.Contains("过温", log.Lines[3]);
        Assert.DoesNotContain(log.Lines, line => line.Contains($"{id:N}"));
    }

    [Fact]
    public void StartTest_RejectsRecipePlanFromDifferentControlGroup()
    {
        var otherDir = Path.Combine(_directory.FullName, "other-group");
        var otherProject = TopologyProject.Create(otherDir, "其他组", new RegularTopologyPlan(new TopologyProfile(false, false, false), [1, 1]));
        var editor = new TopologyEditor(otherProject);
        var otherCab = editor.GetChildren(editor.Root.Id)[0].Id;
        var otherPos = editor.GetChildren(otherCab)[0].Id;
        editor.CreateChannel(otherPos, "电源");
        var otherGroup = editor.CreateGroup(NodeGroupKind.Control, "B组");
        editor.AddToGroup(NodeGroupKind.Control, otherGroup.Id, [otherCab]);
        editor.Save();

        var (flow, recipe) = CreateRecipe();
        var foreignPlan = GroupRecipePlanner.Resolve(new ControlPlanner(otherProject).Resolve(otherGroup.Id), recipe, flow, otherProject.GetChannels());
        Assert.True(foreignPlan.IsReady);

        var id = _positions[0];
        _board.SyncScan(Scanned(id, "A1", "A2"), id, At(1));
        Assert.Throws<ArgumentException>(() => _board.StartTest(id, foreignPlan, At(2)));
        Check(id, ProductPositionState.Standby, ProductState.Pending);
    }

    private void StartScanned(Guid id)
    {
        _board.SyncScan(Scanned(id, $"{id:N}-1", $"{id:N}-2"), id, At(1));
        _board.StartTest(id, _plan, At(2), new(TimeSpan.FromSeconds(1), 1));
    }

    private ScanSession NewSession() => ScanSession.Create(_tree, _tree.Root.Id);

    private ScanSession Scanned(Guid id, params string[] barcodes)
    {
        var session = NewSession();
        foreach (var (index, value) in barcodes.Index()) session.Fill(new(id, index + 1), value);
        return session;
    }

    private void Check(Guid id, ProductPositionState position, ProductState product) =>
        Assert.Equal((position, product), (_board.GetSlot(id).State, _board.GetSlot(id).Product!.State));

    private ChannelSample Power(Guid position, double volts, int minute) => Sample(ChannelOf(position, ChannelFunction.DcSupply), volts, minute);

    private ChannelSample Load(Guid position, double volts, int minute) => Sample(ChannelOf(position, ChannelFunction.Load), volts, minute);

    private Guid ChannelOf(Guid position, ChannelFunction function) =>
        _channels.Single(channel => channel.NodeId == position && channel.Function == function).Id;

    private static ChannelSample Sample(Guid channel, double volts, int minute) =>
        new(channel, At(minute), true, new Dictionary<Quantity, double> { [Quantity.Voltage] = volts });

    private static DateTimeOffset At(int minute) => T0.AddMinutes(minute);

    // 电源 11.4 到 12.6 V，负载 4 到 6 V。
    private static (TestFlow Flow, BurnInRecipe Recipe) CreateRecipe()
    {
        var flow = new TestFlow(Guid.CreateVersion7(), "流程", new StepPlan(
        [
            new PlanStep(FlowFunctions.Power.Code, false), new PlanStep(FlowFunctions.Load.Code, false),
            new PlanStep(FlowFunctions.Hold.Code, false),
            new PlanStep(FlowFunctions.Load.Code, true), new PlanStep(FlowFunctions.Power.Code, true)
        ]));
        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1", flow.Plan.ParameterSteps().ToDictionary(step => step.StepId, step =>
        {
            var (min, max) = step.FunctionCode == FlowFunctions.Power.Code ? (11.4, 12.6) : (4d, 6d);
            return (IReadOnlyDictionary<string, StepParamValue>)new Dictionary<string, StepParamValue>
            {
                [StepParameters.VoltageMinKey] = StepParamValue.FromNumber(min),
                [StepParameters.VoltageMaxKey] = StepParamValue.FromNumber(max)
            };
        }));
        return (flow, new BurnInRecipe("老化配方", "型号X")
        {
            FlowId = flow.Id,
            ParameterPacks = [pack],
            ScheduleGroups = [new(Guid.CreateVersion7(), "组1", [new RecipeStage(pack.Id, StepParamValue.FromNumber(10), "min")])]
        });
    }

    // 其他测试同时写诊断，只收本产品位的。
    private sealed class Log(string filter) : TraceListener
    {
        public List<string> Lines { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { }

        public override void TraceEvent(TraceEventCache? cache, string source, TraceEventType type, int id, string? format, params object?[]? args)
        {
            var text = args is { Length: > 0 } ? string.Format(format!, args) : format ?? "";
            if (text.Contains(filter)) Lines.Add(text);
        }
    }
}
