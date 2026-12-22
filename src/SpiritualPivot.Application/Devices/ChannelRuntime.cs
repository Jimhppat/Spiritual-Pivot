using System.Collections.Concurrent;
using System.Threading.Channels;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Application.Devices;

/// <summary>
/// 一次运行中全部通道的状态。目标和报告进入同一个队列，由一个消费者依次交给内核。
/// 切换实机与仿真就是换一个实例，旧目标和迟到的报告不会带到另一边。
/// </summary>
public sealed class ChannelRuntime : IAsyncDisposable
{
    private readonly Channel<object> _queue = Channel.CreateUnbounded<object>(new() { SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<Guid, ChannelState> _states;
    private readonly TimeSpan _staleAfter;
    private readonly TimeSpan _settleWithin;
    private readonly BusWorker _bus;
    private readonly Task _polling;
    private readonly Task _consuming;

    /// <param name="channels">本次运行的全部通道。</param>
    /// <param name="connect">创建总线调度，报告交给传入的回调。</param>
    /// <param name="staleAfter">读数超过多久算失联，须大于最慢一轮的时长。</param>
    /// <param name="settleWithin">目标下达后多久仍未生效算不一致，须大于一轮的时长加上输出的建立时间。</param>
    public ChannelRuntime(IEnumerable<Guid> channels, Func<Action<ChannelReport>, BusWorker> connect,
        TimeSpan staleAfter, TimeSpan settleWithin)
    {
        _states = new(channels.Select(id => KeyValuePair.Create(id, new ChannelState(id))));
        (_staleAfter, _settleWithin) = (staleAfter, settleWithin);
        _bus = connect(report => _queue.Writer.TryWrite(report));
        _polling = _bus.RunAsync(_stop.Token);
        _consuming = Task.Run(ConsumeAsync);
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
            _states[target.ChannelId] = _states[target.ChannelId].Request(target, SteadyClock.UtcNow);
            try { _bus.Submit(target); }
            catch (InvalidOperationException ex) { Apply(new ChannelRejected(target.ChannelId, SteadyClock.UtcNow, ex.Message)); }
        }
    }

    private void Apply(ChannelReport report) => _states[report.ChannelId] = _states[report.ChannelId].Apply(report);

    /// <summary>返回后不再收发，也不再有新的状态。</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _polling.ConfigureAwait(false);
        _queue.Writer.TryComplete();
        await _consuming.ConfigureAwait(false);
    }
}
