using System.Diagnostics;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Runs;

namespace SpiritualPivot.Application.Runs;

/// <summary>在仿真通道上推进各控制组的自检与老化。</summary>
public sealed class GroupRunner : IAsyncDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(200);

    private readonly ChannelRuntime _runtime;
    private readonly IBlackBoxRecorder? _blackBox;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, (string Name, GroupRun Run)> _runs = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    /// <param name="runtime">仿真通道运行层，由调用方释放。</param>
    /// <param name="blackBox">可选黑匣子记录器。</param>
    public GroupRunner(ChannelRuntime runtime, IBlackBoxRecorder? blackBox = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        (_runtime, _blackBox) = (runtime, blackBox);
        _loop = Task.Run(RunAsync);
    }

    /// <summary>控制组当前的运行状态，没选配方时为空。</summary>
    public GroupRun? Find(Guid groupId)
    {
        lock (_gate) return _runs.TryGetValue(groupId, out var item) ? item.Run : null;
    }

    /// <summary>选好配方后进入初始化，运行中不能重来。</summary>
    public void Initialize(ControlPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        lock (_gate)
        {
            RequireIdle(plan.GroupId);
            _runs[plan.GroupId] = (plan.Path, GroupRun.Initialize(plan.GroupId, plan.Channels));
        }
        Report(plan.GroupId, plan.Path, null, GroupRunState.Initializing, null);
    }

    /// <summary>清除配方后不再跟踪，运行中不能清除。</summary>
    public void Remove(Guid groupId)
    {
        lock (_gate)
        {
            RequireIdle(groupId);
            _runs.Remove(groupId);
        }
    }

    public void StartSelfTest(ControlPlan plan, GroupRunPlan run)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(run);
        if (plan.Conflict is { } conflict) throw new InvalidOperationException(conflict);
        foreach (var channel in run.PoweredChannels) _ = _runtime[channel.ChannelId];
        lock (_gate)
        {
            // 上级和下级控制组会共用通道，同时只能运行一个。
            var busy = _runs.Values.FirstOrDefault(item => item.Run.GroupId != plan.GroupId && item.Run.IsActive &&
                item.Run.Channels.Intersect(plan.Channels).Any());
            if (busy.Run is not null) throw new InvalidOperationException($"“{busy.Name}”正在使用相同的通道，请先停止它。");
            Change(plan.GroupId, item => item.StartSelfTest(run, SteadyClock.UtcNow));
        }
    }

    /// <summary>开始老化，或从暂停处继续。</summary>
    public void StartAging(Guid groupId, FailDebouncePolicy policy)
    {
        lock (_gate) Change(groupId, run => run.StartAging(SteadyClock.UtcNow, policy));
    }

    public void Stop(Guid groupId)
    {
        lock (_gate) Change(groupId, run => run.Stop(SteadyClock.UtcNow));
    }

    /// <summary>重新扫码后作废上一轮结果。</summary>
    public void ResetAfterScan(Guid groupId)
    {
        lock (_gate)
            if (_runs.ContainsKey(groupId)) Change(groupId, run => run.ResetAfterScan(SteadyClock.UtcNow));
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) { await _loop.ConfigureAwait(false); return; }
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task RunAsync()
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false)) Advance();
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    private void Advance()
    {
        lock (_gate)
        {
            foreach (var groupId in _runs.Keys.ToArray())
            {
                try
                {
                    // 先取齐读数再取时刻，读数不会晚于判定时刻。
                    var readings = _runs[groupId].Run.Channels.ToDictionary(id => id, Read);
                    Change(groupId, run => run.Observe(id => readings[id], SteadyClock.UtcNow));
                }
                catch (Exception ex)
                {
                    // 推进出错时先断电，不影响其他控制组。
                    Trace.TraceError("[SpiritualPivot] 控制组 {0} 运行出错：{1}", groupId, ex);
                    Change(groupId, run => run.Fault($"运行出错，已断电。{ex.Message}", SteadyClock.UtcNow));
                }
            }
        }
    }

    // 调用方持有锁。先记下状态，再按输出变化下发。
    private void Change(Guid groupId, Func<GroupRun, GroupRun> step)
    {
        if (!_runs.TryGetValue(groupId, out var item)) throw new InvalidOperationException("请先选择配方。");
        var (previous, next) = (item.Run, step(item.Run));
        if (ReferenceEquals(previous, next)) return;
        _runs[groupId] = (item.Name, next);
        if (!ReferenceEquals(previous.Output, next.Output)) Apply(next.Output, (next.Plan ?? previous.Plan)!.PoweredChannels);
        if (previous.State != next.State || previous.Message != next.Message)
            Report(groupId, item.Name, previous.State, next.State, next.Message);
    }

    private void Apply(RunPack? output, IReadOnlyList<RunChannel> channels)
    {
        foreach (var channel in channels)
        {
            var setpoints = output is null ? Simulation.Setpoints : Simulation.SetpointsOf(output, channel.Function);
            _runtime.Request(new(channel.ChannelId, output is not null, setpoints));
        }
    }

    private RunReading Read(Guid channelId)
    {
        var state = _runtime[channelId];
        return new(_runtime.GetPhase(channelId), state.LastSample, state.Rejection?.Reason ?? (state.Last as ChannelLost)?.Reason);
    }

    private void RequireIdle(Guid groupId)
    {
        if (_runs.TryGetValue(groupId, out var item) && item.Run.IsActive)
            throw new InvalidOperationException($"控制组正在{GroupRunText.Of(item.Run.State)}，请先停止。");
    }

    private void Report(Guid groupId, string name, GroupRunState? from, GroupRunState to, string? message)
    {
        var text = $"{name}：{(from is { } previous ? $"{GroupRunText.Of(previous)} → " : "")}{GroupRunText.Of(to)}{(message is null ? "" : $"，{message}")}";
        if (message is null) Trace.TraceInformation("[SpiritualPivot] {0}", text);
        else Trace.TraceWarning("[SpiritualPivot] {0}", text);
        _blackBox?.Record(BlackBoxCategory.Control, message is null ? BlackBoxSeverity.Info : BlackBoxSeverity.Fault,
            "Group.StateChanged", text, groupId, name);
    }
}
