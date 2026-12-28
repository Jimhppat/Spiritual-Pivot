using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Runs;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>实机与仿真运行模式切换器。</summary>
internal sealed class RunModeSwitch(TopologyPageViewModel topology, ConnectionPageViewModel connections) : IAsyncDisposable
{
    private ITopologyProject? _project;
    private HashSet<Guid> _channels = [];
    private Task _retiring = Task.CompletedTask;

    public bool IsSimulating { get; private set; }
    public IReadOnlyList<ControlPlan> Plans { get; private set; } = [];

    /// <summary>当前通道运行层，未接入时为 null。</summary>
    public ChannelRuntime? Runtime { get; private set; }

    /// <summary>自检与老化的运行器，只在仿真时有。</summary>
    public GroupRunner? Runner { get; private set; }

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
        var previous = Plans;
        Plans = topology.Project is { } saved && saved.GetControlGroups().Count > 0 ? new ControlPlanner(saved).All() : [];
        var project = IsSimulating ? topology.Project : null;
        var channels = project?.GetChannels().Select(channel => channel.Id).ToHashSet() ?? [];
        if (ReferenceEquals(project, _project) && channels.SetEquals(_channels) &&
            previous.Count == Plans.Count && previous.Zip(Plans).All(pair => pair.First.SameTargets(pair.Second))) return;

        if (project is not null && ReferenceEquals(project, _project))
            AppLog.For("运行").Information("通道或控制范围已变化，仿真重新开始，所有输出为关闭");
        RetireSimulation();
        Runtime = project is null ? null : Simulation.Start(channels, AppBlackBox.Recorder);
        Runner = Runtime is null ? null : new GroupRunner(Runtime, AppBlackBox.Recorder);
        (_project, _channels) = (project, channels);
    }

    private void RetireSimulation()
    {
        if (Runtime is not { } runtime || Runner is not { } runner) return;
        (Runtime, Runner) = (null, null);
        var stopping = StopAsync(runner, runtime);
        _retiring = _retiring.IsCompleted ? stopping : Task.WhenAll(_retiring, stopping);
    }

    // 先停运行器，避免它向已结束的通道下发。
    private static async Task StopAsync(GroupRunner runner, ChannelRuntime runtime)
    {
        try
        {
            await runner.DisposeAsync();
            await runtime.DisposeAsync();
        }
        catch (Exception ex) { AppLog.Failure("运行", "结束仿真失败", ex); }
    }

    public async ValueTask DisposeAsync()
    {
        RetireSimulation();
        await _retiring;
    }
}
