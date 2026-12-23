using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>实机与仿真运行模式切换器。</summary>
internal sealed class RunModeSwitch(TopologyPageViewModel topology, ConnectionPageViewModel connections)
{
    private ITopologyProject? _project;
    private HashSet<Guid> _channels = [];

    public bool IsSimulating { get; private set; }

    /// <summary>当前通道运行层，未接入时为 null。</summary>
    public ChannelRuntime? Runtime { get; private set; }

    public Task SwitchAsync(bool simulating) => topology.RunExclusiveAsync(async () =>
    {
        // 硬件连接全部释放后才进入仿真，释放失败则留在实机。
        await connections.SetEnabledAsync(!simulating);
        IsSimulating = simulating;
        AppBlackBox.SetContext(topology.Project?.SnapshotTree().Root.Id, simulating);
        AppBlackBox.Recorder.Record(BlackBoxCategory.System, BlackBoxSeverity.Info, "System.ModeSwitched",
            simulating ? "切换到仿真模式" : "切换到实机模式");
        Sync();
        AppLog.For("运行").Information("已切换到{Mode}", simulating ? "仿真" : "实机");
    });

    /// <summary>按当前模式与已保存通道同步运行层。</summary>
    public void Sync()
    {
        var project = IsSimulating ? topology.Project : null;
        var channels = project?.GetChannels().Select(channel => channel.Id).ToHashSet() ?? [];
        if (ReferenceEquals(project, _project) && channels.SetEquals(_channels)) return;

        if (project is not null && ReferenceEquals(project, _project))
            AppLog.For("运行").Information("通道已变化，仿真重新开始，所有输出为关闭");
        // 虚拟设备不占用硬件，旧的运行层自行收尾，不必等待。
        _ = Runtime?.DisposeAsync().AsTask();
        Runtime = project is null ? null : Simulation.Start(channels, AppBlackBox.Recorder);
        (_project, _channels) = (project, channels);
    }
}
