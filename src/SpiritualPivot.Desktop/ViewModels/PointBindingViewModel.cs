using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>点位绑定视图，维护一个节点控制的 PLC 点位。</summary>
public sealed class PointBindingViewModel : INotifyPropertyChanged
{
    private readonly TopologyPageViewModel _topology;

    internal PointBindingViewModel(TopologyPageViewModel topology) => _topology = topology;

    /// <summary>绑定已改动，可能新建了通道。</summary>
    internal event Action? Edited;

    internal TopologyNodeViewModel? Node { get; private set; }
    internal IReadOnlyList<ChannelTwin> Channels { get; private set; } = [];

    /// <summary>有多个通道时才需要区分点位属于哪个。</summary>
    public bool HasManyChannels => Channels.Count > 1;

    /// <summary>节点绑定的点位，开始时从上到下写。</summary>
    public IReadOnlyList<PointBindingItem> Bindings { get; private set; } = [];
    public bool HasBindings => Bindings.Count != 0;
    public bool CanBind => Node is not null && _topology.Editor is { } editor && editor.GetDevices()
        .Any(device => editor.GetPoints(device.Id).Any(point => PointControl.Supports(point) && !editor.IsBound(point)));
    public bool CanEdit => SelectedBinding is not null;
    public bool CanMoveUp => SelectedBinding is { } item && item != Bindings.FirstOrDefault();
    public bool CanMoveDown => SelectedBinding is { } item && item != Bindings.LastOrDefault();
    public string EmptyMessage => CanBind ? "暂无绑定的点位" : "点位表中没有可绑定的点位";

    public PointBindingItem? SelectedBinding
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(SelectedBinding), nameof(CanEdit), nameof(CanMoveUp), nameof(CanMoveDown));
        }
    }

    /// <summary>显示节点的绑定，仍是同一条时保留选择。</summary>
    internal void Show(TopologyNodeViewModel? node, PointBinding? select = null)
    {
        select ??= SelectedBinding?.Binding;
        Node = node;
        (Channels, Bindings) = node is not null && _topology.Editor is { } editor
            ? (editor.GetChannels(node.Id).ToArray(), ReadBindings(editor, node.Id)) : ([], []);
        Notify(nameof(HasManyChannels), nameof(Bindings), nameof(HasBindings), nameof(CanBind), nameof(EmptyMessage));
        SelectedBinding = Bindings.FirstOrDefault(item => item.Binding == select);
    }

    /// <summary>可以下发且还没有绑定的点位，包括正在编辑的点位。</summary>
    internal IReadOnlyList<BindablePlc> BindablePlcs(PointBinding? current)
    {
        if (_topology.Editor is not { } editor) return [];
        return [.. editor.GetDevices()
            .Select(device => new BindablePlc(device, [.. editor.GetPoints(device.Id)
                .Where(point => PointControl.Supports(point) && (current?.Uses(point) == true || !editor.IsBound(point)))
                .Select(point => new BindablePoint(point))]))
            .Where(plc => plc.Points.Count != 0)];
    }

    /// <summary>保存绑定，节点没有通道时一并新建。</summary>
    internal void Save(PointBinding? current, Guid? channelId, PlcPoint point, string onStart, string onStop) => Edit((editor, node) =>
        current is null ? editor.AddBinding(node.Id, channelId, point, onStart, onStop)
            : editor.UpdateBinding(current, channelId ?? current.ChannelId, point, onStart, onStop));

    internal void Move(PointBinding binding, bool up) => Edit((editor, _) =>
    {
        editor.MoveBinding(binding, up);
        return binding;
    });

    internal void Delete(PointBinding binding) => Edit((editor, _) =>
    {
        editor.DeleteBinding(binding);
        return null;
    });

    private void Edit(Func<TopologyEditor, TopologyNodeViewModel, PointBinding?> action)
    {
        if (_topology.IsBusy || Node is not { } node || _topology.Editor is not { } editor) return;
        Show(node, action(editor, node));
        Edited?.Invoke();
    }

    private PointBindingItem[] ReadBindings(TopologyEditor editor, Guid nodeId)
    {
        var plcs = editor.GetDevices().ToDictionary(device => device.Id, device => device.Name);
        var channels = editor.GetChannels(nodeId).ToDictionary(channel => channel.Id, channel => channel.Name);
        return [.. editor.GetNodeBindings(nodeId).Select(binding => new PointBindingItem(binding,
            editor.GetPoints(binding.DeviceId).First(binding.Uses), plcs[binding.DeviceId], channels[binding.ChannelId], channels.Count > 1))];
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}
