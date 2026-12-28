using System.Collections.Frozen;
using System.Diagnostics;
using System.Threading.Channels;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Application.Devices;

/// <summary>多总线并发调度与分片无锁通道状态运行时。</summary>
public sealed class ChannelRuntime : IAsyncDisposable
{
    private readonly record struct ChannelMessage(int Index, ChannelReport? Report, ChannelTarget? Target);

    private readonly CancellationTokenSource _stop;
    private readonly Lock _disposeGate = new();
    private readonly FrozenDictionary<Guid, int> _index;
    private readonly ChannelState[] _states;
    private readonly ChannelPhase[] _lastPhases;
    private readonly BusWorker?[] _ownerByIndex;
    private readonly Channel<ChannelMessage>[] _shards;
    private readonly TimeSpan _staleAfter;
    private readonly TimeSpan _settleWithin;
    private readonly IBlackBoxRecorder? _blackBox;
    private readonly Action<ChannelSample>? _onSample;
    private readonly BusWorker[] _buses;
    private readonly Task[] _polling;
    private readonly Task[] _consumers;
    private Task? _disposeTask;
    private int _disposing;

    /// <param name="channels">本次运行的全部通道。</param>
    /// <param name="connect">创建单总线调度，报告交给传入回调。</param>
    /// <param name="staleAfter">失联超时，须适配最慢总线的单轮周期。</param>
    /// <param name="settleWithin">目标下达后的等待生效时限。</param>
    /// <param name="blackBox">可选黑匣子记录器。</param>
    /// <param name="onSample">新采样回调，可跨分片并发执行且不得阻塞。</param>
    public ChannelRuntime(IEnumerable<Guid> channels, Func<Action<ChannelReport>, BusWorker> connect,
        TimeSpan staleAfter, TimeSpan settleWithin, IBlackBoxRecorder? blackBox = null,
        Action<ChannelSample>? onSample = null)
        : this(channels, publish => [connect(publish)], staleAfter, settleWithin, blackBox, onSample) { }

    /// <param name="channels">本次运行的全部通道。</param>
    /// <param name="connectBuses">创建多条总线调度，共享报告入口。</param>
    /// <param name="staleAfter">失联超时，须适配最慢总线的单轮周期。</param>
    /// <param name="settleWithin">目标下达后的等待生效时限。</param>
    /// <param name="blackBox">可选黑匣子记录器。</param>
    /// <param name="onSample">新采样回调，可跨分片并发执行且不得阻塞。</param>
    public ChannelRuntime(IEnumerable<Guid> channels, Func<Action<ChannelReport>, IEnumerable<BusWorker>> connectBuses,
        TimeSpan staleAfter, TimeSpan settleWithin, IBlackBoxRecorder? blackBox = null,
        Action<ChannelSample>? onSample = null)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(connectBuses);

        var ids = channels.ToArray();
        _index = ids.Index().ToFrozenDictionary(static pair => pair.Item, static pair => pair.Index);
        _states = [.. ids.Select(static id => new ChannelState(id))];
        _lastPhases = new ChannelPhase[ids.Length];
        _ownerByIndex = new BusWorker?[ids.Length];
        (_staleAfter, _settleWithin, _blackBox, _onSample) = (staleAfter, settleWithin, blackBox, onSample);

        _buses = [.. connectBuses(EnqueueReport)];
        BindBusRoutes();
        var shardCount = ids.Length == 0 ? 0 : Math.Clamp(ids.Length, 1, Environment.ProcessorCount);
        var options = new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        };
        _shards = [.. Enumerable.Range(0, shardCount).Select(_ => Channel.CreateUnbounded<ChannelMessage>(options))];
        _stop = new();
        try
        {
            _polling = [.. _buses.Select(bus => bus.RunAsync(_stop.Token))];
            _consumers = [.. Enumerable.Range(0, shardCount).Select(i => Task.Run(() => ConsumeShardAsync(_shards[i])))];
        }
        catch
        {
            _stop.Cancel();
            foreach (var shard in _shards) shard.Writer.TryComplete();
            _stop.Dispose();
            throw;
        }
    }

    /// <summary>通道的当前不可变快照，任意线程无锁 O(1) 读取。</summary>
    public ChannelState this[Guid channelId] => Volatile.Read(ref _states[IndexOf(channelId)]);

    public ChannelPhase GetPhase(Guid channelId) =>
        this[channelId].GetPhase(SteadyClock.UtcNow, _staleAfter, _settleWithin);

    /// <summary>下达目标后立即返回，是否生效以之后的回读为准。</summary>
    public void Request(ChannelTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var idx = IndexOf(target.ChannelId);
        if (Volatile.Read(ref _disposing) != 0 || !_shards[idx % _shards.Length].Writer.TryWrite(new(idx, null, target)))
            throw new InvalidOperationException("运行已结束，目标未下发。");
    }

    /// <summary>幂等停止全部总线并排空各分片最终状态。</summary>
    public ValueTask DisposeAsync()
    {
        Task task;
        lock (_disposeGate) task = _disposeTask ??= DisposeCoreAsync();
        return new ValueTask(task);
    }

    private void BindBusRoutes()
    {
        foreach (var bus in _buses)
        {
            ArgumentNullException.ThrowIfNull(bus);
            foreach (var channelId in bus.BoundChannels)
            {
                if (!_index.TryGetValue(channelId, out var idx))
                    throw new ArgumentException($"总线绑定的通道 {channelId:D} 不在本次运行中。", nameof(channelId));
                if (_ownerByIndex[idx] is not null)
                    throw new InvalidOperationException($"通道 {channelId:D} 重复绑定到多条总线。");
                _ownerByIndex[idx] = bus;
            }
        }
    }

    private int IndexOf(Guid channelId) => _index.TryGetValue(channelId, out var idx)
        ? idx : throw new KeyNotFoundException("通道不在本次运行中。");

    private void EnqueueReport(ChannelReport report)
    {
        if (report is null || !_index.TryGetValue(report.ChannelId, out var idx)) return;
        _shards[idx % _shards.Length].Writer.TryWrite(new(idx, report, null));
    }

    private async Task ConsumeShardAsync(Channel<ChannelMessage> shard)
    {
        await foreach (var message in shard.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (message.Report is { } report)
            {
                ApplyReport(message.Index, report);
                continue;
            }
            if (message.Target is { } target)
                ApplyTarget(message.Index, target);
        }
    }

    private void ApplyTarget(int idx, ChannelTarget target)
    {
        // 先记录再下发，回读才能与这个目标比较。
        var now = SteadyClock.UtcNow;
        var next = _states[idx].Request(target, now);
        Volatile.Write(ref _states[idx], next);
        RecordSafe(BlackBoxCategory.Control, BlackBoxSeverity.Info, "Channel.TargetRequested",
            target.OutputOn ? "下发打开输出目标" : "下发关闭输出目标", target.ChannelId);
        RecordPhaseTransition(idx, next, now);

        var owner = _ownerByIndex[idx];
        if (owner is null)
        {
            ApplyReport(idx, new ChannelRejected(target.ChannelId, SteadyClock.UtcNow, "通道未绑定到任何总线。"));
            return;
        }
        try { owner.Submit(target); }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException)
        {
            ApplyReport(idx, new ChannelRejected(target.ChannelId, SteadyClock.UtcNow, ex.Message));
        }
    }

    private void ApplyReport(int idx, ChannelReport report)
    {
        var next = _states[idx].Apply(report);
        Volatile.Write(ref _states[idx], next);
        RecordPhaseTransition(idx, next, SteadyClock.UtcNow);
        if (report is ChannelSample sample && ReferenceEquals(next.LastSample, sample) && _onSample is not null)
            NotifySampleSafe(sample);
    }

    private void NotifySampleSafe(ChannelSample sample)
    {
        try { _onSample!(sample); }
        catch (Exception ex) { Trace.TraceError("[SpiritualPivot] 通道新采样回调异常：{0}", ex); }
    }

    private void RecordPhaseTransition(int idx, ChannelState state, DateTimeOffset now)
    {
        if (_blackBox is null) return;
        var phase = state.GetPhase(now, _staleAfter, _settleWithin);
        if (_lastPhases[idx] == phase) return;

        var previous = _lastPhases[idx];
        _lastPhases[idx] = phase;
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

    private async Task DisposeCoreAsync()
    {
        Volatile.Write(ref _disposing, 1);
        try
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(_polling).ConfigureAwait(false);
        }
        finally
        {
            foreach (var shard in _shards) shard.Writer.TryComplete();
            try { await Task.WhenAll(_consumers).ConfigureAwait(false); }
            finally { _stop.Dispose(); }
        }
    }
}
