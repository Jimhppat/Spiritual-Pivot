using System.Collections.Concurrent;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Products;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>并发分片 ProductSlotRuntime 的事件驱动链路、乱序防错与隔离测试。</summary>
public sealed class ProductSlotRuntimeTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("SpiritualPivot.SlotRuntime.");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task EndToEndEventDrivenPipeline_TwoBusesPushSamplesToFailVerdictWithoutPolling()
    {
        var (tree, channels, positions, _, plan, powerLimits, loadLimits) = CreateFixture("e2e", slotCount: 2);
        var powerCh0 = channels.Single(c => c.NodeId == positions[0] && c.Function == ChannelFunction.DcSupply).Id;
        var loadCh1 = channels.Single(c => c.NodeId == positions[1] && c.Function == ChannelFunction.Load).Id;

        var failedSlots = new ConcurrentDictionary<Guid, bool>();
        var bothFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var slotRuntime = new ProductSlotRuntime(tree, channels, change =>
        {
            if (change.Current.Product?.State == ProductState.Fail)
            {
                failedSlots[change.Current.NodeId] = true;
                if (failedSlots.Count == 2) bothFailed.TrySetResult();
            }
        });

        var debounce = new FailDebouncePolicy(TimeSpan.FromSeconds(1), 1);
        for (var i = 0; i < 2; i++)
        {
            await slotRuntime.SyncScanAsync(Scanned(tree, positions[i], $"S{i}-1", $"S{i}-2"), positions[i]);
            await slotRuntime.StartTestAsync(positions[i], plan, debounce);
        }

        // 两条总线分别推送电源过压(13V)和负载过压(8V)，通过 onSample 事件直接驱动两工位判不良。
        var drvA = new FixedVoltageDriver("psu", 13d);
        var drvB = new FixedVoltageDriver("load", 8d);
        var devA = new DeviceDefinition(Guid.CreateVersion7(), "电源", Guid.CreateVersion7(), drvA.Model, "1");
        var devB = new DeviceDefinition(Guid.CreateVersion7(), "负载", Guid.CreateVersion7(), drvB.Model, "1");

        await using var channelRuntime = new ChannelRuntime(
            [powerCh0, loadCh1],
            publish =>
            [
                new BusWorker(new IdlePipe(), [devA], [new(powerCh0, devA.Id, 1)], [drvA], publish, TimeSpan.FromMilliseconds(5), TimeSpan.Zero),
                new BusWorker(new IdlePipe(), [devB], [new(loadCh1, devB.Id, 1)], [drvB], publish, TimeSpan.FromMilliseconds(5), TimeSpan.Zero)
            ],
            staleAfter: TimeSpan.FromSeconds(5),
            settleWithin: TimeSpan.FromSeconds(5),
            onSample: sample =>
            {
                if (!slotRuntime.TryGetChannelFunction(sample.ChannelId, out var fn)) return;
                slotRuntime.TryEnqueueSample(sample, fn == ChannelFunction.DcSupply ? powerLimits : loadLimits, "满载");
            });

        await bothFailed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ProductState.Fail, slotRuntime.GetSlot(positions[0]).Product!.State);
        Assert.Equal(ProductState.Fail, slotRuntime.GetSlot(positions[1]).Product!.State);
    }

    [Fact]
    public async Task SampleProcessedBeforeQueuedReportFault_DoesNotRejectFault()
    {
        var (tree, channels, positions, _, plan, powerLimits, _) = CreateFixture("fault-race", slotCount: 1);
        var pos = positions[0];
        var powerCh = channels.Single(c => c.NodeId == pos && c.Function == ChannelFunction.DcSupply).Id;

        // 线程安全单调时钟：采样时间戳超前于调用者启动时刻，分片在执行命令时才取新时钟。
        var clockTicks = new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero).UtcTicks;
        DateTimeOffset NextClock() => new(Interlocked.Add(ref clockTicks, TimeSpan.TicksPerSecond), TimeSpan.Zero);

        await using var runtime = new ProductSlotRuntime(tree, channels, clock: NextClock);
        await runtime.SyncScanAsync(Scanned(tree, pos, "F1", "F2"), pos);
        await runtime.StartTestAsync(pos, plan);

        // 先入队一条比之前更晚的采样，再推进时钟后触发 ReportFaultAsync；分片盖时间戳确保不会因时间回退抛错。
        var sampleAt = NextClock().AddSeconds(10);
        Interlocked.Exchange(ref clockTicks, sampleAt.UtcTicks);
        Assert.True(runtime.TryEnqueueSample(
            new ChannelSample(powerCh, sampleAt, true, new Dictionary<Quantity, double> { [Quantity.Voltage] = 12 }),
            powerLimits));

        var faulted = await runtime.ReportFaultAsync(pos, "模块过温");
        Assert.Equal(ProductPositionState.Fault, faulted.State);
        Assert.Equal(ProductState.Aborted, faulted.Product!.State);
        Assert.True(faulted.FaultAt >= sampleAt);

        var cleared = await runtime.ClearFaultAsync(pos);
        Assert.Equal(ProductPositionState.Completed, cleared.State);
    }

    [Fact]
    public async Task ThirtyTwoSlotsConcurrentStress_ChangeOnlyCallbacks_AndExceptionIsolation()
    {
        var (tree, channels, positions, _, plan, powerLimits, _) = CreateFixture("stress", slotCount: 32);
        var clockTicks = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero).UtcTicks;
        DateTimeOffset NextClock() => new(Interlocked.Add(ref clockTicks, TimeSpan.TicksPerMillisecond * 10), TimeSpan.Zero);

        var changesByNode = new ConcurrentDictionary<Guid, int>();
        var threwOnce = 0;

        await using var runtime = new ProductSlotRuntime(tree, channels, onChanged: change =>
        {
            if (Interlocked.Exchange(ref threwOnce, 1) == 0) throw new InvalidOperationException("模拟回调异常");
            changesByNode.AddOrUpdate(change.Current.NodeId, 1, static (_, c) => c + 1);
        }, clock: NextClock);

        // 并发装载并启动 32 个工位，同时并发读 GetSlot。
        await Task.WhenAll(positions.Select(async (id, idx) =>
        {
            await runtime.SyncScanAsync(Scanned(tree, id, $"P{idx:D2}-A", $"P{idx:D2}-B"), id);
            await runtime.StartTestAsync(id, plan, new(TimeSpan.FromSeconds(1), 1));
            Assert.Equal(ProductPositionState.Testing, runtime.GetSlot(id).State);
        }));

        // 工位 0 触发非法 Unload 与 NaN 采样，不应影响工位 0 后续及工位 1..31。
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.UnloadAsync(positions[0]));
        var ch0 = channels.Single(c => c.NodeId == positions[0] && c.Function == ChannelFunction.DcSupply).Id;
        Assert.True(runtime.TryEnqueueSample(
            new ChannelSample(ch0, NextClock().AddSeconds(1), true, new Dictionary<Quantity, double> { [Quantity.Voltage] = double.NaN }),
            powerLimits));

        // 对全部 32 个工位连发 10 条稳态合格采样：首次评测后不应再触发重复 onChanged。
        var baseTime = new DateTimeOffset(Interlocked.Read(ref clockTicks), TimeSpan.Zero).AddSeconds(5);
        await Task.WhenAll(positions.Select((id, idx) => Task.Run(() =>
        {
            var ch = channels.Single(c => c.NodeId == id && c.Function == ChannelFunction.DcSupply).Id;
            for (var s = 0; s < 10; s++)
            {
                runtime.TryEnqueueSample(
                    new ChannelSample(ch, baseTime.AddSeconds(s), true, new Dictionary<Quantity, double> { [Quantity.Voltage] = 12 }),
                    powerLimits);
                _ = runtime.GetSlot(id);
            }
        })));

        // 推进时钟越过全部采样时间戳，完成全部 32 工位并校验全为 Pass。
        Interlocked.Exchange(ref clockTicks, baseTime.AddSeconds(30).UtcTicks);
        var finished = await Task.WhenAll(positions.Select(id => runtime.CompleteTestAsync(id)));
        Assert.All(finished, slot => Assert.Equal((ProductPositionState.Completed, ProductState.Pass), (slot.State, slot.Product!.State)));

        // 每个工位最多约 4 次可观测变更（Load、StartTest、首次有效测量、CompleteTest），远低于 10 条采样数。
        foreach (var id in positions)
            Assert.InRange(changesByNode.GetValueOrDefault(id), 3, 4);
    }

    [Fact]
    public async Task SyncScanSnapshotsSafelyOnCallerThread_AndValidatesParityWithBoard()
    {
        var (tree, channels, positions, cabinet, _, _, _) = CreateFixture("scan", slotCount: 2);
        var pos = positions[0];
        var clockTicks = new DateTimeOffset(2026, 12, 27, 11, 0, 0, TimeSpan.Zero).UtcTicks;
        DateTimeOffset NextClock() => new(Interlocked.Add(ref clockTicks, TimeSpan.TicksPerSecond), TimeSpan.Zero);

        await using var runtime = new ProductSlotRuntime(tree, channels, clock: NextClock);
        var session = Scanned(tree, pos, "B1", "B2");

        // 发起 SyncScanAsync 后立刻在调用线程清空原可变 session，入队的快照仍保留 B1/B2。
        var pending = runtime.SyncScanAsync(session, pos);
        session.ClearNode(pos);
        var loaded = await pending;
        Assert.Equal(ProductPositionState.Standby, loaded.State);
        Assert.Equal(["B1", "B2"], loaded.Product!.Barcodes);

        // 校验非法项目、非产品位节点与条码数不匹配。
        var foreign = TopologyTree.CreateProject("外部项目", new TopologyProfile(false, false, false));
        foreign.AddNode(foreign.Root.Id, NodeType.Cabinet, "柜体", 1);
        await Assert.ThrowsAsync<ArgumentException>(() => runtime.SyncScanAsync(ScanSession.Create(foreign, foreign.Root.Id), pos));
        await Assert.ThrowsAsync<ArgumentException>(() => runtime.SyncScanAsync(session, cabinet));

        var changed = tree.Clone();
        changed.SetBarcodeCount(pos, 3);
        await Assert.ThrowsAsync<ArgumentException>(() => runtime.SyncScanAsync(ScanSession.Create(changed, changed.Root.Id), pos));
    }

    [Fact]
    public async Task NonProductChannelsReturnFalse_WrongLimitThrows_AndDisposeDrainsIdempotently()
    {
        var (tree, channels, positions, _, plan, powerLimits, loadLimits) = CreateFixture("dispose", slotCount: 1);
        var pos = positions[0];
        var powerCh = channels.Single(c => c.NodeId == pos && c.Function == ChannelFunction.DcSupply).Id;
        var sharedCabinetCh = channels.Single(c => c.NodeId != pos).Id;

        var runtime = new ProductSlotRuntime(tree, channels);

        // 公共柜体通道与未知通道安全忽略并返回 false。
        Assert.False(runtime.TryGetChannelFunction(sharedCabinetCh, out _));
        Assert.False(runtime.TryEnqueueSample(new ChannelSample(sharedCabinetCh, SteadyClock.UtcNow, true, new Dictionary<Quantity, double>()), powerLimits));
        Assert.False(runtime.TryEnqueueSample(new ChannelSample(Guid.CreateVersion7(), SteadyClock.UtcNow, true, new Dictionary<Quantity, double>()), powerLimits));

        // 通道功能与限值功能不匹配抛出 ArgumentException。
        Assert.True(runtime.TryGetChannelFunction(powerCh, out var fn));
        Assert.Equal(ChannelFunction.DcSupply, fn);
        Assert.Throws<ArgumentException>(() => runtime.TryEnqueueSample(
            new ChannelSample(powerCh, SteadyClock.UtcNow, true, new Dictionary<Quantity, double>()), loadLimits));

        // 并发提交在途命令并立即 DisposeAsync：已入队命令完成，随后请求被拒绝。
        var scanTask = runtime.SyncScanAsync(Scanned(tree, pos, "D1", "D2"), pos);
        var startTask = runtime.StartTestAsync(pos, plan);
        await Task.WhenAll(runtime.DisposeAsync().AsTask(), runtime.DisposeAsync().AsTask());
        await runtime.DisposeAsync();

        Assert.Equal(ProductPositionState.Standby, (await scanTask).State);
        Assert.Equal(ProductPositionState.Testing, (await startTask).State);
        Assert.False(runtime.TryEnqueueSample(new ChannelSample(powerCh, SteadyClock.UtcNow, true, new Dictionary<Quantity, double>()), powerLimits));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => runtime.CompleteTestAsync(pos));
    }

    [Fact]
    public async Task StartTestAsync_RejectsForeignGroupPlan_AndSameTimestampBarcodeReplaceFiresOnChanged()
    {
        var (tree, channels, positions, _, _, _, _) = CreateFixture("group-check", slotCount: 2);
        var (_, _, _, _, foreignPlan, _, _) = CreateFixture("foreign-group", slotCount: 1);

        var fixedTime = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
        var changes = new ConcurrentQueue<ProductSlotChange>();
        await using var runtime = new ProductSlotRuntime(tree, channels, onChanged: changes.Enqueue, clock: () => fixedTime);

        var pos = positions[0];
        await runtime.SyncScanAsync(Scanned(tree, pos, "A1", "A2"), pos);
        await Assert.ThrowsAsync<ArgumentException>(() => runtime.StartTestAsync(pos, foreignPlan));

        // 相同时间戳下替换待机产品条码仍必须触发 onChanged。
        var beforeCount = changes.Count;
        var replaced = await runtime.SyncScanAsync(Scanned(tree, pos, "B1", "B2"), pos);
        Assert.Equal(["B1", "B2"], replaced.Product!.Barcodes);
        Assert.Equal(beforeCount + 1, changes.Count);
    }

    private (TopologyTree Tree, IReadOnlyList<ChannelTwin> Channels, Guid[] Positions, Guid Cabinet,
        GroupRecipePlan Plan, TestLimitSet PowerLimits, TestLimitSet LoadLimits) CreateFixture(string name, int slotCount)
    {
        var project = TopologyProject.Create(Path.Combine(_root.FullName, name), name,
            new RegularTopologyPlan(new TopologyProfile(false, false, false), [1, slotCount]));
        var editor = new TopologyEditor(project);
        var cabinet = editor.GetChildren(editor.Root.Id)[0].Id;
        var positions = editor.GetChildren(cabinet).Select(n => n.Id).ToArray();
        editor.SetBarcodeCount(positions, 2);

        var functions = new Dictionary<Guid, ChannelFunction>();
        foreach (var id in positions)
        {
            functions[editor.CreateChannel(id, "电源").Id] = ChannelFunction.DcSupply;
            functions[editor.CreateChannel(id, "负载").Id] = ChannelFunction.Load;
        }
        functions[editor.CreateChannel(cabinet, "公共").Id] = ChannelFunction.DcSupply;
        editor.SetChannelFunctions(functions, _ => TestDevices.Easy302);

        var group = editor.CreateGroup(NodeGroupKind.Control, "A组");
        editor.AddToGroup(NodeGroupKind.Control, group.Id, [cabinet]);
        editor.Save();

        var tree = project.SnapshotTree();
        var channels = project.GetChannels();
        var flow = new TestFlow(Guid.CreateVersion7(), "流程", new StepPlan([
            new PlanStep(FlowFunctions.Power.Code, false), new PlanStep(FlowFunctions.Load.Code, false),
            new PlanStep(FlowFunctions.Hold.Code, false),
            new PlanStep(FlowFunctions.Load.Code, true), new PlanStep(FlowFunctions.Power.Code, true)
        ]));
        var steps = flow.Plan.ParameterSteps();
        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1", steps.ToDictionary(step => step.StepId, step =>
        {
            var (min, max) = step.FunctionCode == FlowFunctions.Power.Code ? (11.4, 12.6) : (4d, 6d);
            return (IReadOnlyDictionary<string, StepParamValue>)new Dictionary<string, StepParamValue>
            {
                [StepParameters.VoltageMinKey] = StepParamValue.FromNumber(min),
                [StepParameters.VoltageMaxKey] = StepParamValue.FromNumber(max)
            };
        }));
        var recipe = new BurnInRecipe("并发配方", "SP-RT")
        {
            FlowId = flow.Id,
            ParameterPacks = [pack],
            ScheduleGroups = [new(Guid.CreateVersion7(), "组1", [new RecipeStage(pack.Id, StepParamValue.FromNumber(10), "min")])]
        };
        var plan = GroupRecipePlanner.Resolve(new ControlPlanner(project).Resolve(group.Id), recipe, flow, channels);
        var powerLimits = TestLimitSet.FromStep(pack, steps.Single(s => s.FunctionCode == FlowFunctions.Power.Code));
        var loadLimits = TestLimitSet.FromStep(pack, steps.Single(s => s.FunctionCode == FlowFunctions.Load.Code));
        return (tree, channels, positions, cabinet, plan, powerLimits, loadLimits);
    }

    private static ScanSession Scanned(TopologyTree tree, Guid nodeId, params string[] barcodes)
    {
        var session = ScanSession.Create(tree, tree.Root.Id);
        foreach (var (index, value) in barcodes.Index()) session.Fill(new(nodeId, index + 1), value);
        return session;
    }

    private sealed class IdlePipe : IBytePipe
    {
        public CancellationToken Closed => CancellationToken.None;
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => default;
        public ValueTask DisposeAsync() => default;
    }

    private sealed class FixedVoltageDriver(string model, double voltage) : IDeviceDriver, IDevice
    {
        public string Model { get; } = model;
        public int LineCount => 1;
        public ValueTask<IDevice> AttachAsync(IBytePipe pipe, string address, CancellationToken cancellationToken) => new(this);
        public ValueTask<IReadOnlyList<LineSample>> ReadAsync(CancellationToken cancellationToken) =>
            new([new LineSample(1, true, new Dictionary<Quantity, double> { [Quantity.Voltage] = voltage })]);
        public ValueTask ApplyAsync(LineTarget target, CancellationToken cancellationToken) => default;
    }
}
