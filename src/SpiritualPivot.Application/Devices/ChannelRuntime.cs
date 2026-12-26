using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Application.Devices;

/// <summary>单次运行的全通道状态与单队列消费者。</summary>
public sealed class ChannelRuntime : IAsyncDisposable
{
    private readonly Channel<object> _queue = Channel.CreateUnbounded<object>(new() { SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _disposeGate = new();
    private readonly ConcurrentDictionary<Guid, ChannelState> _states;
    private readonly Dictionary<Guid, ChannelPhase> _lastPhases;
    private readonly TimeSpan _staleAfter;
    private readonly TimeSpan _settleWithin;
    private readonly IBlackBoxRecorder? _blackBox;
    private readonly BusWorker _bus;
    private readonly Task _polling;
    private readonly Task _consuming;
    private Task? _disposeTask;

    /// <param name="channels">本次运行的全部通道。</param>
    /// <param name="connect">创建总线调度，报告交给传入的回调。</param>
    /// <param name="staleAfter">读数超过多久算失联，须大于最慢一轮的时长。</param>
    /// <param name="settleWithin">目标下达后的等待生效时限。</param>
    /// <param name="blackBox">可选黑匣子记录器，仅记录目标下发与阶段跃迁。</param>
    public ChannelRuntime(IEnumerable<Guid> channels, Func<Action<ChannelReport>, BusWorker> connect,
        TimeSpan staleAfter, TimeSpan settleWithin, IBlackBoxRecorder? blackBox = null)
    {
        var ids = channels.ToArray();
        _states = new(ids.Select(id => KeyValuePair.Create(id, new ChannelState(id))));
        _lastPhases = ids.ToDictionary(id => id, _ => ChannelPhase.Unknown);
        (_staleAfter, _settleWithin, _blackBox) = (staleAfter, settleWithin, blackBox);
        try
        {
            _bus = connect(report => _queue.Writer.TryWrite(report));
            _polling = _bus.RunAsync(_stop.Token);
            _consuming = Task.Run(ConsumeAsync);
        }
        catch
        {
            _stop.Dispose();
            throw;
        }
    }

    /// <summary>通道的当前状态，可在任意线程读取。</summary>
    public ChannelState this[Guid channelId] => _states[channelId];

    public ChannelPhase GetPhase(Guid channelId) =>
        _states[channelId].GetPhase(SteadyClock.UtcNow, _staleAfter, _settleWithin);

    /// <summary>下达目标后立即返回，是否生效以之后的回读为准。</summary>
    public void Request(ChannelTarget target)
    {
        if (!_states.ContainsKey(target.ChannelId)) throw new KeyNotFoundException("通道不在本次运行中。");
        if (!_queue.Writer.TryWrite(target)) throw new InvalidOperationException("运行已结束，目标未下发。");
    }

    private async Task ConsumeAsync()
    {
        await foreach (var item in _queue.Reader.ReadAllAsync())
        {
            if (item is ChannelReport report)
            {
                Apply(report);
                continue;
            }

            // 先记录再下发，回读才能与这个目标比较。
            var target = (ChannelTarget)item;
            var now = SteadyClock.UtcNow;
            var next = _states[target.ChannelId].Request(target, now);
            _states[target.ChannelId] = next;
            RecordSafe(BlackBoxCategory.Control, BlackBoxSeverity.Info, "Channel.TargetRequested",
                target.OutputOn ? "下发打开输出目标" : "下发关闭输出目标", target.ChannelId);
            RecordPhaseTransition(next, now);
            try { _bus.Submit(target); }
            catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException)
            {
                Apply(new ChannelRejected(target.ChannelId, SteadyClock.UtcNow, ex.Message));
            }
        }
    }

    private void Apply(ChannelReport report)
    {
        var next = _states[report.ChannelId].Apply(report);
        _states[report.ChannelId] = next;
        RecordPhaseTransition(next, SteadyClock.UtcNow);
    }

    private void RecordPhaseTransition(ChannelState state, DateTimeOffset now)
    {
        if (_blackBox is null) return;
        var phase = state.GetPhase(now, _staleAfter, _settleWithin);
        if (_lastPhases[state.ChannelId] == phase) return;

        var previous = _lastPhases[state.ChannelId];
        _lastPhases[state.ChannelId] = phase;
        var severity = phase switch
        {
            ChannelPhase.Lost when !state.IsShutdownConfirmed => BlackBoxSeverity.Critical,
            ChannelPhase.Lost or ChannelPhase.Rejected or ChannelPhase.Mismatch => BlackBoxSeverity.Fault,
            _ => BlackBoxSeverity.Info
        };
        var summary = phase == ChannelPhase.Lost && !state.IsShutdownConfirmed
            ? $"通道失联且关断未确认（原阶段：{previous}）"
            : $"通道阶段切换：{previous} → {phase}";
        RecordSafe(BlackBoxCategory.Control, severity, "Channel.PhaseChanged", summary, state.ChannelId);
    }

    private void RecordSafe(BlackBoxCategory category, BlackBoxSeverity severity, string action, string summary, Guid targetId)
    {
        if (_blackBox is null) return;
        try { _blackBox.Record(category, severity, action, summary, targetId); }
        catch (Exception ex) { Trace.TraceError("[SpiritualPivot] 通道运行写入黑匣子失败：{0}", ex); }
    }

    /// <summary>返回后不再收发，也不再有新的状态。</summary>
    public ValueTask DisposeAsync()
    {
        Task task;
        lock (_disposeGate) _disposeTask ??= DisposeCoreAsync();
        task = _disposeTask;
        return new ValueTask(task);
    }

    private async Task DisposeCoreAsync()
    {
        try
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            await _polling.ConfigureAwait(false);
        }
        finally
        {
            _queue.Writer.TryComplete();
            try { await _consuming.ConfigureAwait(false); }
            finally { _stop.Dispose(); }
        }
    }
}
