using System.ComponentModel;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>节点绑定页，维护节点的通道。</summary>
public sealed class NodeBindingPageViewModel : INotifyPropertyChanged
{
    private readonly TopologyPageViewModel _topology;
    private TopologyNodeViewModel? _lastTopologySelection;

    public NodeBindingPageViewModel(TopologyPageViewModel topology)
    {
        _topology = topology;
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
    public IReadOnlyList<ChannelTwin> Channels { get; private set; } = [];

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

    public ChannelTwin? SelectedChannel
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(SelectedChannel), nameof(CanEditChannel));
        }
    }

    internal void Reload()
    {
        var preferred = _topology.SelectedNode != _lastTopologySelection ? _topology.SelectedNode : SelectedNode;
        _lastTopologySelection = _topology.SelectedNode;
        var channelId = SelectedChannel?.Id;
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
        ChannelEdited(SelectedChannel?.Id);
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

    private void ChannelEdited(Guid? channelId)
    {
        SelectedNode?.RefreshCounts();
        RefreshChannels(channelId);
        _topology.NotifyEdited();
    }

    private void RefreshChannels(Guid? channelId)
    {
        (Channels, PositionsWithoutChannel) = SelectedNode is { } node && _topology.Editor is { } editor
            ? (editor.GetChannels(node.Id).ToArray(), editor.GetProductPositionsWithoutChannel(node.Id)) : ([], []);
        Notify(nameof(Channels), nameof(HasChannels), nameof(CanCreateMissing));
        SelectedChannel = Channels.FirstOrDefault(channel => channel.Id == channelId) ?? Channels.FirstOrDefault();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}
