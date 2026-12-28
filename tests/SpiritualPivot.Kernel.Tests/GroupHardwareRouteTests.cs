using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>控制组按能力契约编译硬件通道路由、模式校验与降级边界测试。</summary>
public sealed class GroupHardwareRouteTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("SpiritualPivot.HardwareRoute.");

    private static readonly DeviceModel Supply4 = new("psu-4ch", "四路电源", "电源", 32, LineCount: 4)
    {
        Modes = [FunctionMode.VoltageSource]
    };

    private static readonly DeviceModel LoadBasic4 = new("load-4ch", "常规负载", "电子负载", 32, LineCount: 4)
    {
        Modes =
        [
            FunctionMode.LoadConstantCurrent, FunctionMode.LoadConstantVoltage,
            FunctionMode.LoadConstantPower, FunctionMode.LoadConstantResistance
        ]
    };

    private static readonly DeviceModel BidirectionalExclusive = new("bidir-ex", "双向源载", "双向源载", null, LineCount: 4)
    {
        Modes =
        [
            FunctionMode.VoltageSource,
            FunctionMode.LoadConstantCurrent, FunctionMode.LoadConstantVoltage,
            FunctionMode.LoadConstantPower, FunctionMode.LoadConstantResistance,
            FunctionMode.LoadLed
        ]
    };

    private static readonly DeviceModel MissingModel = new("gone-drv", "缺少驱动 gone-drv", "缺少驱动", 32, IsMissing: true);

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void MultiBusMultiDeviceResolution_OrdersByPhysicalTree_AndSupportsExclusiveBusAndLed()
    {
        var project = TopologyProject.Create(Path.Combine(_root.FullName, "multi"), "多总线");
        var editor = new TopologyEditor(project);
        editor.SetChildCount(editor.Root.Id, 1);
        var cabinet = editor.GetChildren(editor.Root.Id).Single().Id;
        editor.SetChildCount(cabinet, 2);
        var leaves = editor.GetChildren(cabinet).Select(n => n.Id).ToArray();

        var busPsu = editor.CreateBus("电源总线", new TcpClientEndpoint("127.0.0.1", 502));
        var busBidir = editor.CreateBus("独占负载总线", new TcpClientEndpoint("127.0.0.1", 503));
        var psuDev = editor.CreateDevices(busPsu.Id, Supply4, "电源-01", 3)[0];
        var bidirDev = editor.CreateDevices(busBidir.Id, BidirectionalExclusive, "双向源载-A", 1)[0];

        var ch0P = editor.CreateChannel(leaves[0], "供电");
        var ch0L = editor.CreateChannel(leaves[0], "负载");
        var ch1P = editor.CreateChannel(leaves[1], "供电");
        var ch1L = editor.CreateChannel(leaves[1], "负载");
        var models = ModelLookup(Supply4, BidirectionalExclusive);
        editor.SetChannelFunctions(new Dictionary<Guid, ChannelFunction>
        {
            [ch0P.Id] = ChannelFunction.DcSupply,
            [ch0L.Id] = ChannelFunction.Load,
            [ch1P.Id] = ChannelFunction.DcSupply,
            [ch1L.Id] = ChannelFunction.Load
        }, models);
        editor.SetChannelBindings([
            new(ch0P.Id, psuDev.Id, 1),
            new(ch1P.Id, psuDev.Id, 2),
            new(ch0L.Id, bidirDev.Id, 1),
            new(ch1L.Id, bidirDev.Id, 2)
        ]);

        var group = editor.CreateGroup(NodeGroupKind.Control, "A组");
        editor.AddToGroup(NodeGroupKind.Control, group.Id, leaves);
        editor.Save();

        var (flow, recipe) = CreateFlowAndRecipe(includePower: true, includeLoad: true, loadMode: "LED");
        var resolved = GroupRecipePlanner.Resolve(
            new ControlPlanner(project).Resolve(group.Id), recipe, flow, ContextOf(project, models));

        Assert.True(resolved.IsReady);
        Assert.Equal(2, resolved.FunctionHardware.Count);
        var powerHw = resolved.FunctionHardware[0];
        var loadHw = resolved.FunctionHardware[1];
        Assert.Equal(("power", "电源", ChannelFunction.DcSupply), (powerHw.FunctionCode, powerHw.Category, powerHw.ChannelFunction));
        Assert.Equal([FunctionMode.VoltageSource], powerHw.RequiredModes);
        Assert.Equal(
            [("电源总线", "电源-01", "3", 1, "供电"), ("电源总线", "电源-01", "3", 2, "供电")],
            powerHw.Targets.Select(t => (t.BusName, t.DeviceName, t.Station, t.Line, t.ChannelName)));

        Assert.Equal(("load", "电子负载", ChannelFunction.Load), (loadHw.FunctionCode, loadHw.Category, loadHw.ChannelFunction));
        Assert.Equal([FunctionMode.LoadLed], loadHw.RequiredModes);
        Assert.Equal(
            [("独占负载总线", "双向源载-A", "", 1, "负载"), ("独占负载总线", "双向源载-A", "", 2, "负载")],
            loadHw.Targets.Select(t => (t.BusName, t.DeviceName, t.Station, t.Line, t.ChannelName)));
    }

    [Fact]
    public void SharedControlGroupAncestorChannel_CoversChildLeavesOnce_AndDoesNotLeakOutsideGroup()
    {
        var profile = new TopologyProfile(EnableLayer: true, EnableSlot: false, EnableFixture: false);
        var project = TopologyProject.CreateEmpty(Path.Combine(_root.FullName, "ancestor"), "上级通道", profile);
        var editor = new TopologyEditor(project);
        editor.SetChildCount(editor.Root.Id, 1);
        var cabinet = editor.GetChildren(editor.Root.Id).Single().Id;
        editor.SetChildCount(cabinet, 2);
        var layers = editor.GetChildren(cabinet).Select(n => n.Id).ToArray();
        editor.SetChildCount(layers[0], 2);
        editor.SetChildCount(layers[1], 1);
        var layer0Pos = editor.GetChildren(layers[0]).Select(n => n.Id).ToArray();
        var layer1Pos = editor.GetChildren(layers[1]).Single().Id;

        var bus = editor.CreateBus("主总线", new TcpClientEndpoint("127.0.0.1", 502));
        var psu = editor.CreateDevices(bus.Id, Supply4, "电源", 1)[0];
        var load = editor.CreateDevices(bus.Id, LoadBasic4, "负载", 2)[0];

        // 组 A 拥有层 1（层 1 挂 1 路供电，2 个产品位各挂 1 路负载）；柜体上的供电属于组外，不得泄漏到组 B。
        var cabP = editor.CreateChannel(cabinet, "柜供电");
        var layer0P = editor.CreateChannel(layers[0], "层供电");
        var pos0L = editor.CreateChannel(layer0Pos[0], "位1载");
        var pos1L = editor.CreateChannel(layer0Pos[1], "位2载");
        var layer1L = editor.CreateChannel(layer1Pos, "层2载");
        var models = ModelLookup(Supply4, LoadBasic4);
        editor.SetChannelFunctions(new Dictionary<Guid, ChannelFunction>
        {
            [cabP.Id] = ChannelFunction.DcSupply,
            [layer0P.Id] = ChannelFunction.DcSupply,
            [pos0L.Id] = ChannelFunction.Load,
            [pos1L.Id] = ChannelFunction.Load,
            [layer1L.Id] = ChannelFunction.Load
        }, models);
        editor.SetChannelBindings([
            new(cabP.Id, psu.Id, 1),
            new(layer0P.Id, psu.Id, 2),
            new(pos0L.Id, load.Id, 1),
            new(pos1L.Id, load.Id, 2),
            new(layer1L.Id, load.Id, 3)
        ]);

        var groupA = editor.CreateGroup(NodeGroupKind.Control, "组A");
        var groupB = editor.CreateGroup(NodeGroupKind.Control, "组B");
        editor.AddToGroup(NodeGroupKind.Control, groupA.Id, [layers[0]]);
        editor.AddToGroup(NodeGroupKind.Control, groupB.Id, [layers[1]]);
        editor.Save();

        var (flow, recipe) = CreateFlowAndRecipe(includePower: true, includeLoad: true, loadMode: "CC");
        var planner = new ControlPlanner(project);
        var ctx = ContextOf(project, models);

        var planA = GroupRecipePlanner.Resolve(planner.Resolve(groupA.Id), recipe, flow, ctx);
        Assert.True(planA.IsReady);
        Assert.Single(planA.FunctionHardware[0].Targets);
        Assert.Equal(2, planA.FunctionHardware[1].Targets.Count);

        var planB = GroupRecipePlanner.Resolve(planner.Resolve(groupB.Id), recipe, flow, ctx);
        Assert.False(planB.IsReady);
        Assert.Empty(planB.FunctionHardware);
        Assert.Contains(planB.Issues, issue => issue.Contains("直流供电"));
    }

    [Fact]
    public void StrictLeafCoverage_Unmapped_MissingDriver_LineRange_Function_AndModeMismatch_FailClosedWithoutCascade()
    {
        using var spec = new OfflineControlProject();
        var editor = new TopologyEditor(spec.Project);
        var bus = editor.GetBuses().Single();
        var psu = editor.CreateDevices(bus.Id, Supply4, "电源A", 10)[0];
        var load = editor.CreateDevices(bus.Id, LoadBasic4, "负载A", 11)[0];
        var existing = spec.Project.GetChannels();
        var models = ModelLookup(TestDevices.Smart, Supply4, LoadBasic4);

        // 先保留第 3 层的旧未选功能通道（ChannelFunction.None），前 2 层设为 DcSupply。
        editor.SetChannelFunctions(new Dictionary<Guid, ChannelFunction>
        {
            [existing[0].Id] = ChannelFunction.DcSupply,
            [existing[1].Id] = ChannelFunction.DcSupply
        }, models);
        editor.SetChannelBindings([new(existing[0].Id, psu.Id, 1), new(existing[1].Id, psu.Id, 2)]);
        editor.Save();

        var (plcPowerFlow, plcPowerRecipe) = CreateFlowAndRecipe(includePlc: true, includePower: true, includeLoad: false);
        var planner = new ControlPlanner(spec.Project);
        var missingLeaf = GroupRecipePlanner.Resolve(planner.Resolve(spec.Group), plcPowerRecipe, plcPowerFlow, ContextOf(spec.Project, models));
        Assert.False(missingLeaf.IsReady);
        Assert.Contains(missingLeaf.Issues, issue => issue.Contains("未选功能") && issue.Contains("直流供电"));
        Assert.Empty(missingLeaf.FunctionHardware);
        Assert.Empty(missingLeaf.ContactorBindings);
        Assert.Empty(missingLeaf.PlcContactors);

        // 补齐第 3 层功能但不映射 -> 报未映射。
        editor = new TopologyEditor(spec.Project);
        editor.SetChannelFunctions(new Dictionary<Guid, ChannelFunction> { [existing[2].Id] = ChannelFunction.DcSupply }, models);
        editor.Save();
        var unmapped = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), plcPowerRecipe, plcPowerFlow, ContextOf(spec.Project, models));
        Assert.False(unmapped.IsReady);
        Assert.Contains(unmapped.Issues, issue => issue.Contains("尚未映射"));

        // 全部映射到电源A，但模拟缺驱动 -> 3 路共享同一模块，去重后只报 1 条缺驱动且不级联路号/功能/模式错。
        editor = new TopologyEditor(spec.Project);
        editor.SetChannelBindings([new(existing[2].Id, psu.Id, 3)]);
        editor.Save();
        var missingDriverCtx = ContextOf(spec.Project, d => d.Id == psu.Id ? MissingModel : models(d));
        var missingDriver = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), plcPowerRecipe, plcPowerFlow, missingDriverCtx);
        Assert.False(missingDriver.IsReady);
        var onlyIssue = Assert.Single(missingDriver.Issues);
        Assert.Contains("缺少驱动", onlyIssue);

        // 路号越界（LineCount = 2，但映射了第 3 路）-> 只报路号越界，不级联功能/模式错。
        var smallPsu = Supply4 with { LineCount = 2 };
        var lineOverflow = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), plcPowerRecipe, plcPowerFlow,
            ContextOf(spec.Project, d => d.Id == psu.Id ? smallPsu : models(d)));
        Assert.False(lineOverflow.IsReady);
        Assert.Contains("超出驱动路数上限", Assert.Single(lineOverflow.Issues));

        // 模块不支持通道功能（把电源模型替换成仅支持 Load 的模型）-> 不级联模式错。
        var wrongFn = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), plcPowerRecipe, plcPowerFlow,
            ContextOf(spec.Project, d => d.Id == psu.Id ? LoadBasic4 : models(d)));
        Assert.False(wrongFn.IsReady);
        Assert.All(wrongFn.Issues, issue => Assert.Contains("不支持“直流供电”功能", issue));

        // 补齐 3 路负载并映射到 LoadBasic4（无 LED），测试 LED 模式阻断与未引用 LED 包不误报。
        editor = new TopologyEditor(spec.Project);
        var loadChs = spec.Layers[..3].Select(id => editor.CreateChannel(id, "负载")).ToArray();
        editor.SetChannelFunctions(loadChs.ToDictionary(c => c.Id, _ => ChannelFunction.Load), models);
        editor.SetChannelBindings([.. loadChs.Select((c, i) => new ChannelBinding(c.Id, load.Id, i + 1))]);
        editor.Save();

        var (ledFlow, ledRecipe) = CreateFlowAndRecipe(includePlc: true, includePower: true, includeLoad: true, loadMode: "LED");
        var modeMismatch = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), ledRecipe, ledFlow, ContextOf(spec.Project, models));
        Assert.False(modeMismatch.IsReady);
        Assert.Contains(modeMismatch.Issues, issue => issue.Contains("负载A") && issue.Contains("LED"));
        Assert.Empty(modeMismatch.FunctionHardware);
        Assert.Empty(modeMismatch.ContactorBindings);

        // 排程仅引用 CC 包，存在未引用的 LED 包 -> 不触发误报，就绪通过。
        var loadStepId = ledFlow.Plan.ParameterSteps().Single(s => s.FunctionCode == FlowFunctions.Load.Code).StepId;
        var ccPack = new RecipeParameterPack(Guid.CreateVersion7(), "CC包",
            new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
            {
                [loadStepId] = new Dictionary<string, StepParamValue> { [StepParameters.LoadModeKey] = StepParamValue.FromText("CC") }
            });
        var unusedLedPack = new RecipeParameterPack(Guid.CreateVersion7(), "备用LED包",
            new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
            {
                [loadStepId] = new Dictionary<string, StepParamValue> { [StepParameters.LoadModeKey] = StepParamValue.FromText("LED") }
            });
        var ccOnlyRecipe = ledRecipe with
        {
            ParameterPacks = [ccPack, unusedLedPack],
            ScheduleGroups = [new(Guid.CreateVersion7(), "组1", [new RecipeStage(ccPack.Id, StepParamValue.FromNumber(10), "min")])]
        };
        var ok = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), ccOnlyRecipe, ledFlow, ContextOf(spec.Project, models));
        Assert.True(ok.IsReady);
        Assert.Equal(2, ok.FunctionHardware.Count);
    }

    [Fact]
    public void PlcOnlyRecipe_SimulationMode_AndRenameSameTargetsRegression_BehaveAsContracted()
    {
        using var spec = new OfflineControlProject(power: false);
        var models = ModelLookup(TestDevices.Smart, Supply4);

        // 1. 节点改名（无 PLC 绑定）不触发 ControlPlan.SameTargets 变化，避免误重启仿真。
        var beforeRename = new ControlPlanner(spec.Project).Resolve(spec.Group);
        var tree = spec.Project.SnapshotTree();
        tree.RenameNode(spec.Layers[0], "改名层1");
        spec.Project.Save(tree);
        var afterRename = new ControlPlanner(spec.Project).Resolve(spec.Group);
        Assert.True(beforeRename.SameTargets(afterRename));
        Assert.Contains("改名层1", afterRename.Nodes[0].Path);

        // 2. 仿真模式（RequireHardwareBindings: false）在未配置映射/驱动时仍允许就绪。
        var simEditor = new TopologyEditor(spec.Project);
        simEditor.SetChannelFunctions(
            spec.Channels[..3].ToDictionary(id => id, _ => ChannelFunction.DcSupply),
            models);
        simEditor.Save();
        var (powerFlow, powerRecipe) = CreateFlowAndRecipe(includePower: true, includeLoad: false);
        var simCtx = ContextOf(spec.Project, models, requireHardwareBindings: false);
        var simReady = GroupRecipePlanner.Resolve(afterRename, powerRecipe, powerFlow, simCtx);
        Assert.True(simReady.IsReady);
        Assert.Empty(simReady.FunctionHardware);

        // 3. 仿真模式下零通道控制组仍阻断。
        var editor = new TopologyEditor(spec.Project);
        foreach (var ch in spec.Project.GetChannels()) editor.DeleteChannel(ch.NodeId, ch.Id);
        editor.Save();
        var zeroChSim = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), powerRecipe, powerFlow,
            ContextOf(spec.Project, models, requireHardwareBindings: false));
        Assert.False(zeroChSim.IsReady);
        Assert.Contains("逻辑通道", zeroChSim.BlockingReason);

        // 4. 纯 PLC 配方即使无逻辑通道与硬件模块映射也应就绪。
        editor = new TopologyEditor(spec.Project);
        editor.AddPoint(spec.Switch(200).Bind(new(PointOwnerKind.Control, spec.Group), PointRole.GroupRun));
        editor.Save();
        var (plcOnlyFlow, plcOnlyRecipe) = CreateFlowAndRecipe(includePlc: true, includePower: false, includeLoad: false);
        var plcOnly = GroupRecipePlanner.Resolve(new ControlPlanner(spec.Project).Resolve(spec.Group), plcOnlyRecipe, plcOnlyFlow,
            ContextOf(spec.Project, models, requireHardwareBindings: true));
        Assert.True(plcOnly.IsReady);
        Assert.Single(plcOnly.ContactorBindings);
        Assert.Empty(plcOnly.FunctionHardware);
    }

    [Fact]
    public void DuplicateLineConflict_CyclicScopeNodes_AndSimulationFunctionMismatch_FailClosedSafely()
    {
        using var spec = new OfflineControlProject(power: false);
        var editor = new TopologyEditor(spec.Project);
        var bus = editor.GetBuses().Single();
        var psu = editor.CreateDevices(bus.Id, Supply4, "电源A", 10)[0];
        var models = ModelLookup(TestDevices.Smart, Supply4);
        editor.SetChannelFunctions(
            spec.Channels[..3].ToDictionary(id => id, _ => ChannelFunction.DcSupply),
            models);
        editor.Save();

        var controlPlan = new ControlPlanner(spec.Project).Resolve(spec.Group);
        var (powerFlow, powerRecipe) = CreateFlowAndRecipe(includePower: true, includeLoad: false);

        // 1. 同组内两条通道映射到同一 (DeviceId, Line) 必须阻断。
        ChannelBinding[] duplicateLine =
        [
            new(spec.Channels[0], psu.Id, 1),
            new(spec.Channels[1], psu.Id, 1),
            new(spec.Channels[2], psu.Id, 2)
        ];
        var dupCtx = new HardwareRouteContext(
            spec.Project.GetChannels(), duplicateLine, spec.Project.GetBuses(), spec.Project.GetDevices(), models, RequireHardwareBindings: true);
        var dupResult = GroupRecipePlanner.Resolve(controlPlan, powerRecipe, powerFlow, dupCtx);
        Assert.False(dupResult.IsReady);
        Assert.Contains(dupResult.Issues, issue => issue.Contains("重复映射"));

        // 2. 仿真模式下，仅配置直流供电的控制组运行拉载配方必须阻断。
        var (loadFlow, loadRecipe) = CreateFlowAndRecipe(includePower: false, includeLoad: true, loadMode: "CC");
        var simMismatch = GroupRecipePlanner.Resolve(controlPlan, loadRecipe, loadFlow,
            ContextOf(spec.Project, models, requireHardwareBindings: false));
        Assert.False(simMismatch.IsReady);
        Assert.Contains(simMismatch.Issues, issue => issue.Contains("拉载"));

        // 3. 构造带环的 ControlScopeNode 不得陷入死循环。
        var idA = Guid.CreateVersion7();
        var idB = Guid.CreateVersion7();
        var cyclicPlan = (ControlPlan)Activator.CreateInstance(
            typeof(ControlPlan),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            null,
            [
                spec.Group,
                "环组",
                new[] { spec.Cabinet },
                Array.Empty<TopologyNode>(),
                new ControlScopeNode[] { new(idA, idB, "A", IsLeaf: true), new(idB, idA, "B", IsLeaf: false) },
                new[] { spec.Channels[0] },
                new Dictionary<string, ContactorResolution>()
            ],
            null)!;
        var cyclicResult = GroupRecipePlanner.Resolve(cyclicPlan, powerRecipe, powerFlow, dupCtx);
        Assert.False(cyclicResult.IsReady);
    }

    private static HardwareRouteContext ContextOf(
        TopologyProject project, Func<DeviceDefinition, DeviceModel> modelOf, bool requireHardwareBindings = true) =>
        new(project.GetChannels(), project.GetChannelBindings(), project.GetBuses(), project.GetDevices(), modelOf, requireHardwareBindings);

    private static Func<DeviceDefinition, DeviceModel> ModelLookup(params DeviceModel[] models)
    {
        var map = models.ToDictionary(m => m.Id, StringComparer.Ordinal);
        return device => map.TryGetValue(device.Model, out var found)
            ? found
            : new DeviceModel(device.Model, $"缺少驱动 {device.Model}", "缺少驱动", device.IsExclusive ? null : int.MaxValue, IsMissing: true);
    }

    private static (TestFlow Flow, BurnInRecipe Recipe) CreateFlowAndRecipe(
        bool includePlc = false, bool includePower = false, bool includeLoad = false, string? loadMode = null)
    {
        var items = new List<PlanItem>();
        PlanStep? loadStep = null;
        if (includePlc) items.Add(new PlanStep(FlowFunctions.Plc.Code, false));
        if (includePower) items.Add(new PlanStep(FlowFunctions.Power.Code, false));
        if (includeLoad) { loadStep = new PlanStep(FlowFunctions.Load.Code, false); items.Add(loadStep); }
        items.Add(new PlanStep(FlowFunctions.Hold.Code, false));
        if (includeLoad) items.Add(new PlanStep(FlowFunctions.Load.Code, true));
        if (includePower) items.Add(new PlanStep(FlowFunctions.Power.Code, true));
        if (includePlc) items.Add(new PlanStep(FlowFunctions.Plc.Code, true));

        var flow = new TestFlow(Guid.CreateVersion7(), "硬件路由流程", new StepPlan(items));
        var stepParams = new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>();
        if (loadStep is not null && loadMode is not null)
        {
            stepParams[loadStep.StepId] = new Dictionary<string, StepParamValue>
            {
                [StepParameters.LoadModeKey] = StepParamValue.FromText(loadMode)
            };
        }
        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1", stepParams);
        var recipe = new BurnInRecipe("路由配方", "SP-HW")
        {
            FlowId = flow.Id,
            ParameterPacks = [pack],
            ScheduleGroups = [new(Guid.CreateVersion7(), "组1", [new RecipeStage(pack.Id, StepParamValue.FromNumber(10), "min")])]
        };
        return (flow, recipe);
    }
}
