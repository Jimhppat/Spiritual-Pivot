using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.Logging;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>
/// 实机与仿真的切换。实机只使用硬件连接，仿真只使用虚拟设备，通道状态不带到另一边。
/// 每次启动都是实机，不记住上次的选择。
/// </summary>
internal sealed class RunModeSwitch(TopologyPageViewModel topology, ConnectionPageViewModel connections)
{
    private ITopologyProject? _project;
    private HashSet<Guid> _channels = [];

    public bool IsSimulating { get; private set; }

    /// <summary>当前的运行层。没有打开项目时为 null，实机在接入真实设备之前也为 null。</summary>
    public ChannelRuntime? Runtime { get; private set; }

    public Task SwitchAsync(bool simulating) => topology.RunExclusiveAsync(async () =>
    {
        // 硬件连接全部释放后才进入仿真，释放失败则留在实机。
        await connections.SetEnabledAsync(!simulating);
        IsSimulating = simulating;
        Sync();
        AppLog.For("运行").Information("已切换到{Mode}", simulating ? "仿真" : "实机");
    });

    /// <summary>按当前方式和已保存的通道准备运行层。项目和通道都没有变化时，不打断正在进行的仿真。</summary>
    public void Sync()
    {
        var project = IsSimulating ? topology.Project : null;
        var channels = project?.GetChannels().Select(channel => channel.Id).ToHashSet() ?? [];
        if (ReferenceEquals(project, _project) && channels.SetEquals(_channels)) return;

        if (project is not null && ReferenceEquals(project, _project))
            AppLog.For("运行").Information("通道已变化，仿真重新开始，所有输出为关闭");
        // 虚拟设备不占用硬件，旧的运行层自行收尾，不必等待。
        _ = Runtime?.DisposeAsync().AsTask();
        Runtime = project is null ? null : Simulation.Start(channels);
        (_project, _channels) = (project, channels);
    }
}
