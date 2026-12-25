using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>通道映射页，维护通道和它对应的模块路号。</summary>
public sealed class ChannelMapPageViewModel : INotifyPropertyChanged
{
    private readonly TopologyPageViewModel _topology;
    private readonly ConnectionPageViewModel _connections;
    private TopologyNodeViewModel? _lastTopologySelection;

    public ChannelMapPageViewModel(TopologyPageViewModel topology, ConnectionPageViewModel connections)
    {
        (_topology, _connections) = (topology, connections);
        topology.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TopologyPageViewModel.IsBusy) or nameof(TopologyPageViewModel.CanSave))
                Notify(e.PropertyName);
        };
    }

    public bool HasProject => _topology.HasProject;
    public bool IsBusy => _topology.IsBusy;
    public bool CanSave => _topology.CanSave;
    public IReadOnlyList<TopologyNodeViewModel> Roots => _topology.Roots.FirstOrDefault()?.Children ?? [];
    public bool HasNodes => Roots.Count != 0;
    public string EmptyMessage => HasProject ? "暂无物理节点" : "尚未打开项目";
    public bool HasSelection => SelectedNode is not null;
    public bool HasChannels => Channels.Count != 0;
    public bool CanEditChannel => SelectedChannel is not null;
    public bool CanUnmap => SelectedChannel?.Binding is not null;
    public bool CanMapAll { get; private set; }
    public IReadOnlyList<ChannelItem> Channels { get; private set; } = [];

    /// <summary>选中节点范围内还没有通道的产品位。</summary>
    internal IReadOnlyList<TopologyNode> PositionsWithoutChannel { get; private set; } = [];
    public bool CanCreateMissing => PositionsWithoutChannel.Count != 0;

    public TopologyNodeViewModel? SelectedNode
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(SelectedNode), nameof(HasSelection));
            RefreshChannels(null);
        }
    }

    public ChannelItem? SelectedChannel
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(SelectedChannel), nameof(CanEditChannel), nameof(CanUnmap));
        }
    }

    internal void Reload()
    {
        var preferred = _topology.SelectedNode != _lastTopologySelection ? _topology.SelectedNode : SelectedNode;
        _lastTopologySelection = _topology.SelectedNode;
        var channelId = SelectedChannel?.Channel.Id;
        // 缩减拓扑、切换项目或放弃修改后，原选中项可能已脱离当前树。
        var item = preferred;
        while (item?.Parent is { } parent)
        {
            if (!parent.Children.Contains(item)) preferred = parent;
            item = parent;
        }
        if (item != _topology.Roots.FirstOrDefault() || preferred is null or { Type: NodeType.Project })
            preferred = Roots.FirstOrDefault();
        for (var ancestor = preferred?.Parent; ancestor is not null; ancestor = ancestor.Parent)
            ancestor.IsExpanded = true;
        Notify(nameof(Roots), nameof(HasNodes), nameof(HasProject), nameof(EmptyMessage), nameof(CanSave));
        if (SelectedNode != preferred)
        {
            SelectedNode = preferred;
            return;
        }
        RefreshChannels(channelId);
    }

    internal void CreateChannel()
    {
        if (SelectedNode is not { } node || _topology.Editor is not { } editor) return;
        ChannelEdited(editor.CreateChannel(node.Id).Id);
    }

    internal void CreateMissingChannels()
    {
        if (SelectedNode is not { } node || _topology.Editor is not { } editor) return;
        foreach (var position in PositionsWithoutChannel) editor.CreateChannel(position.Id);
        ChannelEdited(SelectedChannel?.Channel.Id);
    }

    internal void RenameChannel(ChannelTwin channel, string name)
    {
        if (SelectedNode is not { } node || _topology.Editor is not { } editor) return;
        editor.RenameChannel(node.Id, channel.Id, name);
        ChannelEdited(channel.Id);
    }

    internal void DeleteChannel(ChannelTwin channel)
    {
        if (SelectedNode is not { } node || _topology.Editor is not { } editor) return;
        editor.DeleteChannel(node.Id, channel.Id);
        ChannelEdited(null);
    }

    /// <summary>有路数的模块，按总线和从站号排列。</summary>
    internal IReadOnlyList<ModuleOption> GetModules()
    {
        if (_topology.Editor is not { } editor) return [];
        var channels = AllChannels(editor);
        var occupied = editor.GetChannelBindings().ToLookup(item => item.DeviceId);
        var devices = editor.GetDevices().ToLookup(device => device.BusId);
        return [.. editor.GetBuses().SelectMany(bus => devices[bus.Id].OrderBy(device => device.IsExclusive ? 0 : int.Parse(device.Address)))
            .Select(device => new LineModule(device, _connections.Drivers.ModelOf(device).LineCount)).Where(module => module.LineCount > 0)
            .Select(module => new ModuleOption(module, ModuleName(editor, module.Device),
                occupied[module.Device.Id].ToDictionary(item => item.Line, item => channels[item.ChannelId])))];
    }

    internal void Map(IReadOnlyCollection<ChannelBinding> bindings)
    {
        if (_topology.Editor is not { } editor) return;
        editor.SetChannelBindings(bindings);
        ChannelEdited(SelectedChannel?.Channel.Id);
    }

    internal void Unmap(ChannelTwin channel)
    {
        if (_topology.Editor is not { } editor) return;
        editor.ClearChannelBinding(channel.Id);
        ChannelEdited(channel.Id);
    }

    /// <summary>选中范围内的通道，按物理顺序。</summary>
    internal IReadOnlyList<ChannelTwin> GetScopeChannels() => SelectedNode is { } node && _topology.Editor is { } editor
        ? [.. editor.EnumerateNodes(node.Id).SelectMany(item => editor.GetChannels(item.Id))] : [];

    internal MapPreview Preview(IReadOnlyList<ChannelTwin> scope, IReadOnlyList<ModuleOption> modules, Guid startDevice, int startLine)
    {
        if (_topology.Editor is not { } editor) return new([], [], "尚未打开项目。");
        var current = editor.GetChannelBindings();
        var plan = ChannelBindingPlan.Create([.. scope.Select(channel => channel.Id)], [.. modules.Select(item => item.Module)], startDevice, startLine, current);
        var before = current.ToDictionary(item => item.ChannelId);
        var names = modules.ToDictionary(item => item.DeviceId, item => item.Name);
        var rows = plan.Bindings.Zip(scope, (binding, channel) => new MapPreviewRow(ChannelName(editor, channel), Target(binding),
            before.TryGetValue(channel.Id, out var old) && old != binding ? $"原为 {Describe(editor, old)}" : "")).ToArray();
        var problem = plan.Conflicts.Count > 0
            ? $"{Target(plan.Conflicts[0])} 已被 {AllChannels(editor)[plan.Conflicts[0].ChannelId]} 使用" +
                (plan.Conflicts.Count > 1 ? $"，共 {plan.Conflicts.Count} 路冲突。" : "。")
            : plan.Unplaced > 0 ? $"路数不够，还差 {plan.Unplaced} 路。" : null;
        return new(rows, plan.Bindings, problem);

        string Target(ChannelBinding binding) => $"{names[binding.DeviceId]} / 第 {binding.Line} 路";
    }

    /// <summary>映射结果，模块缺少驱动或没有这一路时注明。</summary>
    private string Describe(TopologyEditor editor, ChannelBinding binding)
    {
        var device = editor.GetDevices().Single(item => item.Id == binding.DeviceId);
        var model = _connections.Drivers.ModelOf(device);
        var note = model.IsMissing ? "  ·  缺少驱动" : binding.Line > model.LineCount ? "  ·  型号没有这一路" : "";
        return $"{ModuleName(editor, device)} / 第 {binding.Line} 路{note}";
    }

    private static string ModuleName(TopologyEditor editor, DeviceDefinition device) =>
        $"{editor.GetBuses().Single(bus => bus.Id == device.BusId).Name} / {device.Name}";

    private static Dictionary<Guid, string> AllChannels(TopologyEditor editor) => editor.EnumerateNodes(editor.Root.Id)
        .SelectMany(node => editor.GetChannels(node.Id)).ToDictionary(channel => channel.Id, channel => ChannelName(editor, channel));

    /// <summary>从柜体开始的完整路径加通道名。</summary>
    private static string ChannelName(TopologyEditor editor, ChannelTwin channel)
    {
        var names = new Stack<string>([channel.Name]);
        for (var node = editor.GetNode(channel.NodeId); node.ParentId is Guid parent; node = editor.GetNode(parent)) names.Push(node.Name);
        return string.Join(" / ", names);
    }

    private void ChannelEdited(Guid? channelId)
    {
        SelectedNode?.RefreshCounts();
        RefreshChannels(channelId);
        _topology.NotifyEdited();
    }

    private void RefreshChannels(Guid? channelId)
    {
        (Channels, PositionsWithoutChannel, CanMapAll) = ([], [], false);
        if (SelectedNode is { } node && _topology.Editor is { } editor)
        {
            var bindings = editor.GetChannelBindings().ToDictionary(item => item.ChannelId);
            Channels = [.. editor.GetChannels(node.Id).Select(channel => bindings.TryGetValue(channel.Id, out var binding)
                ? new ChannelItem(channel, binding, Describe(editor, binding)) : new ChannelItem(channel, null, "未映射"))];
            PositionsWithoutChannel = editor.GetProductPositionsWithoutChannel(node.Id);
            CanMapAll = editor.EnumerateNodes(node.Id).Any(item => editor.GetChannelCount(item.Id) > 0);
        }
        Notify(nameof(Channels), nameof(HasChannels), nameof(CanCreateMissing), nameof(CanMapAll));
        SelectedChannel = Channels.FirstOrDefault(item => item.Channel.Id == channelId) ?? Channels.FirstOrDefault();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}
