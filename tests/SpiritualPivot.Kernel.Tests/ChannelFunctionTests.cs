using Dapper;
using DeviceLibrary;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Drivers;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;
using static SpiritualPivot.Kernel.Channels.ChannelFunction;

namespace SpiritualPivot.Kernel.Tests;

public sealed class ChannelFunctionTests : IDisposable
{
    private static readonly DeviceModel Supply = new("supply", "电源", "电源", 127, LineCount: 4) { Modes = [FunctionMode.VoltageSource] };
    private static readonly DeviceModel Sink = new("sink", "负载", "负载", 127, LineCount: 4) { Modes = [FunctionMode.LoadConstantCurrent] };
    private static readonly DeviceModel Both = new("both", "源载", "双向源载", 127, LineCount: 4)
        { Modes = [FunctionMode.VoltageSource, FunctionMode.LoadConstantCurrent, FunctionMode.LoadLed] };

    private readonly string _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Functions.").FullName;
    private readonly TopologyProject _project;
    private readonly DeviceDefinition _supply, _sink, _both;
    private readonly ChannelTwin[] _input, _load;

    /// <summary>两个产品位，各有“输入”和“负载”通道，三种模块各一个。</summary>
    public ChannelFunctionTests()
    {
        _project = TopologyProject.Create(_directory, "功能", new RegularTopologyPlan(new TopologyProfile(false, false, false), [1, 2]));
        var editor = new TopologyEditor(_project);
        var positions = editor.EnumerateNodes(editor.Root.Id).Where(node => node.Type == NodeType.ProductPosition).ToArray();
        _input = [.. positions.Select(node => editor.CreateChannel(node.Id, "输入"))];
        _load = [.. positions.Select(node => editor.CreateChannel(node.Id, "负载"))];
        var bus = editor.CreateBus("总线", new SerialEndpoint("COM3"));
        _supply = editor.CreateDevices(bus.Id, Supply, "电源", station: 1)[0];
        _sink = editor.CreateDevices(bus.Id, Sink, "负载", station: 2)[0];
        _both = editor.CreateDevices(bus.Id, Both, "源载", station: 3)[0];
        editor.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void EveryMode_HasAName_AndBelongsToASelectableFunction()
    {
        Assert.Equal(Enum.GetValues<ChannelFunction>().Except([None]), ChannelFunctions.All);
        foreach (var function in ChannelFunctions.All)
        {
            var modes = Enum.GetValues<FunctionMode>().Where(mode => ChannelFunctions.FunctionOf(mode) == function).ToArray();
            Assert.NotEmpty(modes);
            Assert.Equal(modes.Length, modes.Select(ChannelFunctions.TextOf).Distinct().Count());
        }
        Assert.Equal(ChannelFunctions.All.Count, ChannelFunctions.All.Select(ChannelFunctions.TextOf).Distinct().Count());
    }

    [Fact]
    public void Modules_DeclareFunctionsByCategory_NotByModel()
    {
        var every = Enum.GetValues<WorkMode>().ToDictionary(mode => mode, _ => (IReadOnlyList<Setpoint>)[Setpoint.Voltage]);
        Assert.Equal([FunctionMode.VoltageSource], Of(new PowerSupplyProfile { Lines = 1, MaxVoltage = 1, MaxCurrent = 1, MaxPower = 1 }));
        Assert.Equal([FunctionMode.LoadConstantCurrent, FunctionMode.LoadConstantResistance], Of(new LoadProfile
            { Lines = 1, Modes = LoadModes.ConstantCurrent | LoadModes.ConstantResistance, MaxVoltage = 1, MaxCurrent = 1, MaxPower = 1 }));
        // 双向源载的每种模式都有对应，快慢恒流算同一种。
        Assert.Equal(Enum.GetValues<FunctionMode>(), Of(Bidirectional(every)));
        var only = new DeviceModel("m", "m", "双向源载", 1) { Modes = Of(Bidirectional(new() { [WorkMode.Supply] = [Setpoint.Voltage] })) };
        Assert.Equal((true, false, false), (only.Supports(DcSupply), only.Supports(ChannelFunction.Load), only.Supports(None)));
        Assert.Empty(TestDevices.Drivers.Models[0].Modes);

        static IReadOnlyList<FunctionMode> Of(DeviceProfile profile) => FunctionModes.Of(profile);
        static BidirectionalProfile Bidirectional(Dictionary<WorkMode, IReadOnlyList<Setpoint>> modes) =>
            new() { Lines = 1, Modes = modes, MinVoltage = 0, MaxVoltage = 1, MaxCurrent = 1, MaxPower = 1 };
    }

    [Fact]
    public void Function_IsSavedWithTheChannel_AndKeptByRename()
    {
        var editor = new TopologyEditor(_project);
        editor.SetChannelFunctions(Functions(), ModelOf);
        editor.RenameChannel(_load[0].NodeId, _load[0].Id, "主负载");
        editor.Save();

        var next = new TopologyEditor(Reopen());
        Assert.Equal([("输入", DcSupply), ("主负载", ChannelFunction.Load)], next.GetChannels(_load[0].NodeId).Select(item => (item.Name, item.Function)));
        next.SetChannelFunctions(Functions(), ModelOf);
        Assert.False(next.HasChanges);
        Assert.Throws<KeyNotFoundException>(() => next.SetChannelFunctions(
            new Dictionary<Guid, ChannelFunction> { [_input[0].Id] = Charge, [Guid.CreateVersion7()] = Charge }, ModelOf));
        Assert.Equal(DcSupply, next.GetChannels(_input[0].NodeId)[0].Function);
    }

    [Fact]
    public void OldProject_OpensWithoutFunctions_KeepsMappings_AndUnknownFunctionIsRefused()
    {
        var editor = new TopologyEditor(_project);
        editor.SetChannelBindings([new(_input[0].Id, _sink.Id, 1)]);
        editor.Save();
        Execute("ALTER TABLE ChannelTwins DROP COLUMN Function;");

        var project = Reopen();
        Assert.All(project.GetChannels(), channel => Assert.Equal(None, channel.Function));
        editor = new TopologyEditor(project);
        // 没有功能的映射照常保留，也不妨碍换型号。
        editor.UpdateDevice(_sink with { Model = "supply" }, Supply);
        editor.SetChannelFunctions(new Dictionary<Guid, ChannelFunction> { [_load[0].Id] = Discharge }, ModelOf);
        editor.Save();
        Assert.Equal(Discharge, Reopen().GetChannels().Single(item => item.Id == _load[0].Id).Function);
        Assert.Single(Reopen().GetChannelBindings());

        Execute("UPDATE ChannelTwins SET Function = 'AcSupply';");
        Assert.Contains("“AcSupply”无法识别", Assert.Throws<InvalidDataException>(() => Reopen()).Message);
    }

    [Fact]
    public void ChangingFunction_ReleasesOnlyMappingsTheModuleCannotDo()
    {
        var editor = Mapped();
        var next = new Dictionary<Guid, ChannelFunction> { [_input[0].Id] = ChannelFunction.Load, [_input[1].Id] = ChannelFunction.Load };
        Assert.Equal([new ChannelBinding(_input[0].Id, _supply.Id, 1)], editor.PreviewFunctionChange(next, ModelOf));
        Assert.Equal(4, editor.GetChannelBindings().Count);
        editor.SetChannelFunctions(next, ModelOf);
        Assert.Equal(new[] { _input[1].Id, _load[0].Id, _load[1].Id }.Order(), editor.GetChannelBindings().Select(item => item.ChannelId).Order());

        // 缺少驱动时不知道能不能做，映射保留。
        editor = Mapped();
        editor.SetChannelFunctions(next, device => ModelOf(device) with { IsMissing = true });
        Assert.Equal(4, editor.GetChannelBindings().Count);
    }

    [Fact]
    public void NewModel_MustDoTheMappedFunctions()
    {
        var editor = Mapped();
        editor.Save();
        editor = new TopologyEditor(_project);
        Assert.Contains("不能做“直流供电”，但第 1 路", Assert.Throws<InvalidOperationException>(
            () => editor.UpdateDevice(_supply with { Model = "sink" }, Sink)).Message);
        Assert.False(editor.HasChanges);
        editor.UpdateDevice(_supply with { Model = "both" }, Both);
        Assert.True(editor.HasChanges);
    }

    [Fact]
    public void Plan_NeedsAFunction_AndSkipsModulesThatCannotDoIt()
    {
        LineModule[] modules = [new(_supply, Supply), new(_sink, Sink), new(_both, Both)];
        Assert.Contains("“输入”还没有选择功能", Reject([_input[0]], new ChannelColumn("输入", _supply.Id)));
        ChannelTwin[] scope = [With(_input[0], DcSupply), With(_load[0], ChannelFunction.Load), With(_input[1], DcSupply), With(_load[1], ChannelFunction.Load)];
        Assert.Contains("模块“负载”不能做“直流供电”", Reject(scope, new ChannelColumn("输入", _sink.Id)));
        // 两种功能共用队伍时，起始模块都要能做。
        Assert.Contains("为通道“负载”另选", Reject(scope, new("输入", _supply.Id), new("负载", null)));

        // 电源排满后跳过负载，接到源载。
        var plan = ChannelBindingPlan.Create(scope, [new("输入", _supply.Id, 4), new("负载", _sink.Id, 4)], modules, []);
        Assert.Equal([(_input[0].Id, _supply.Id, 4), (_input[1].Id, _both.Id, 1), (_load[0].Id, _sink.Id, 4), (_load[1].Id, _both.Id, 1)],
            plan.Bindings.Select(item => (item.ChannelId, item.DeviceId, item.Line)));
        Assert.Single(plan.Overlaps);

        string Reject(ChannelTwin[] channels, params ChannelColumn[] columns) => Assert.Throws<InvalidOperationException>(
            () => ChannelBindingPlan.Create(channels, columns, modules, [])).Message;
    }

    [Fact]
    public void MapColumns_ListOnlyModulesThatFit()
    {
        ModuleOption[] modules = [Option(_supply, Supply), Option(_sink, Sink), Option(_both, Both)];
        var columns = MapColumnChoice.Create([_input[0], With(_load[0], ChannelFunction.Load), .. New("采样", DcSupply), .. New("备用", ChannelFunction.Load),
            .. New("充电", Charge)], modules);
        Assert.Equal(["未选功能", "拉载", "直流供电", "拉载", "电池充电"], columns.Select(column => column.Function));
        Assert.Equal(["不映射"], columns[0].Starts);
        // 前面没有能映射的，不提供“接在上一个后面”。
        Assert.Equal(["不映射", "负载", "源载"], columns[1].Starts);
        Assert.Equal(new ChannelColumn("负载", _sink.Id), columns[1].ToColumn());
        Assert.Equal(["不映射", "接在上一个后面", "电源", "源载"], columns[2].Starts);
        Assert.Equal(_supply.Id, columns[2].ToColumn()?.StartDevice);
        Assert.Equal(_sink.Id, columns[3].ToColumn()?.StartDevice);
        Assert.Equal((false, null), (columns[4].CanMap, columns[4].ToColumn()));

        // 功能相同的默认接着排，同名但功能不同时取都能做的模块。
        columns = MapColumnChoice.Create([.. New("甲", DcSupply), .. New("乙", DcSupply), .. New("丙", DcSupply), .. New("丙", ChannelFunction.Load)], modules);
        Assert.Null(columns[1].ToColumn()!.StartDevice);
        Assert.Equal(("不一致", "源载"), (columns[2].Function, columns[2].Starts[^1]));
        Assert.Equal(3, columns[2].Starts.Count);
        Assert.Equal("恒流、LED", modules[2].ModesOf(ChannelFunction.Load));

        static ModuleOption Option(DeviceDefinition device, DeviceModel model) => new(new(device, model), device.Name, new Dictionary<int, string>());
        ChannelTwin[] New(string name, ChannelFunction function) => [new(Guid.CreateVersion7(), _input[0].NodeId, name, function)];
    }

    [Fact]
    public void FunctionChoice_GroupsByName_AndReportsOnlyChanges()
    {
        var choices = FunctionChoice.Create([With(_input[0], DcSupply), With(_load[0], ChannelFunction.Load), With(_input[1], Charge), With(_load[1], ChannelFunction.Load)]);
        Assert.Equal([("输入", "不一致", -1), ("负载", "拉载", 1)], choices.Select(item => (item.Name, item.Placeholder, item.SelectedIndex)));
        Assert.Empty(FunctionChoice.ChangesOf(choices));
        choices[0].SelectedIndex = 0;
        Assert.Equal([KeyValuePair.Create(_input[1].Id, DcSupply)], FunctionChoice.ChangesOf(choices));
        Assert.Equal(("未选功能", -1), FunctionChoice.Create([_input[0]]).Select(item => (item.Placeholder, item.SelectedIndex)).Single());
    }

    /// <summary>输入接电源和源载，负载接负载和源载。</summary>
    private TopologyEditor Mapped()
    {
        var editor = new TopologyEditor(_project);
        editor.SetChannelFunctions(Functions(), ModelOf);
        editor.SetChannelBindings([new(_input[0].Id, _supply.Id, 1), new(_input[1].Id, _both.Id, 1), new(_load[0].Id, _sink.Id, 1), new(_load[1].Id, _both.Id, 2)]);
        return editor;
    }

    private Dictionary<Guid, ChannelFunction> Functions() =>
        _input.Select(item => (item.Id, DcSupply)).Concat(_load.Select(item => (item.Id, ChannelFunction.Load))).ToDictionary();

    private static ChannelTwin With(ChannelTwin channel, ChannelFunction function) => channel with { Function = function };

    private static DeviceModel ModelOf(DeviceDefinition device) => new[] { Supply, Sink, Both }.Single(model => model.Id == device.Model);

    private TopologyProject Reopen() => TopologyProject.Open(_project.DatabaseFilePath);

    private void Execute(string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _project.DatabaseFilePath, Pooling = false }.ToString());
        connection.Open();
        connection.Execute(sql);
    }
}
