using System.Diagnostics;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Application.Devices;

/// <summary>
/// 一次连接一个实例，独占管道并逐台收发，把驱动的异常全部转换为通道报告。
/// 管道由取得它的一方在 <see cref="RunAsync"/> 返回后释放。
/// </summary>
public sealed class BusWorker
{
    private sealed class Station(DeviceDefinition definition, IDeviceDriver driver)
    {
        public readonly DeviceDefinition Definition = definition;
        public readonly IDeviceDriver Driver = driver;
        public readonly Dictionary<int, Guid> Channels = [];
        public IDevice? Device;
        public bool Failing;
    }

    private static readonly TimeSpan RecoveryLimit = TimeSpan.FromSeconds(5);
    private readonly IBytePipe _pipe;
    private readonly Action<ChannelReport> _publish;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _quiet;
    private readonly List<Station> _stations = [];
    private readonly Dictionary<Guid, (Station Station, int Line)> _routes = [];
    private readonly Dictionary<Guid, ChannelTarget> _pending = [];
    private readonly SemaphoreSlim _wake = new(0);
    private readonly Lock _gate = new();
    private bool _stopped;

    /// <param name="pipe">这条总线的管道。</param>
    /// <param name="devices">这条总线上的设备。</param>
    /// <param name="bindings">这些设备的通道绑定。</param>
    /// <param name="drivers">程序支持的全部驱动。</param>
    /// <param name="publish">只应入队，由唯一的消费者交给内核。</param>
    /// <param name="interval">两轮读取之间的间隔。</param>
    /// <param name="quiet">收发失败后，总线须静默多久才继续。须覆盖设备最慢应答超出读取超时的部分。</param>
    public BusWorker(IBytePipe pipe, IEnumerable<DeviceDefinition> devices, IEnumerable<ChannelBinding> bindings,
        IEnumerable<IDeviceDriver> drivers, Action<ChannelReport> publish, TimeSpan interval, TimeSpan quiet)
    {
        (_pipe, _publish, _interval, _quiet) = (pipe, publish, interval, quiet);
        var models = drivers.ToDictionary(driver => driver.Model);
        foreach (var device in devices)
            _stations.Add(new Station(device, models.GetValueOrDefault(device.Model) ??
                throw new InvalidOperationException($"设备“{device.Name}”的型号“{device.Model}”没有对应的驱动。")));
        foreach (var binding in bindings)
        {
            var station = _stations.Single(item => item.Definition.Id == binding.DeviceId);
            if (binding.Line < 1 || binding.Line > station.Driver.LineCount)
                throw new InvalidOperationException($"设备“{station.Definition.Name}”没有第 {binding.Line} 路。");
            station.Channels.Add(binding.Line, binding.ChannelId);
            _routes.Add(binding.ChannelId, (station, binding.Line));
        }
        // 没有绑定通道的设备不轮询，离线时才不会白白占用总线。
        _stations.RemoveAll(station => station.Channels.Count == 0);
    }

    /// <summary>每个通道只保留最新目标，未送达的旧目标直接被取代。</summary>
    public void Submit(ChannelTarget target)
    {
        lock (_gate)
        {
            if (!_routes.ContainsKey(target.ChannelId)) throw new KeyNotFoundException("通道未绑定到该总线。");
            if (_stopped) throw new InvalidOperationException("总线未连接，目标未下发。");
            _pending[target.ChannelId] = target;
            if (_wake.CurrentCount == 0) _wake.Release();
        }
    }

    /// <summary>取下一个目标。时刻在同一把锁内取得，不会早于取出的目标；没有目标时，此前提交的都已处理。</summary>
    private ChannelTarget? TakeNext(out DateTimeOffset at)
    {
        lock (_gate)
        {
            at = SteadyClock.UtcNow;
            // 关闭输出始终优先。
            var next = _pending.Values.MinBy(target => target.OutputOn);
            if (next is not null) _pending.Remove(next.ChannelId);
            return next;
        }
    }

    /// <summary>一直运行到断线或取消，收发异常不会抛出。返回前所有通道都已报告失联。</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // 离开调用方的同步上下文，驱动不必考虑界面线程。
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _pipe.Closed);
        var reason = "总线已断开。";
        try
        {
            while (true)
            {
                foreach (var station in _stations)
                {
                    DateTimeOffset at;
                    while (TakeNext(out at) is { } target) await ApplyAsync(target, at, stop.Token);
                    await CallAsync(station, at, station.Channels.Values,
                        async device => Publish(station, at, await device.ReadAsync(stop.Token)), stop.Token);
                }
                await _wake.WaitAsync(_interval, stop.Token);
            }
        }
        // 断线原因由连接管理器记录，这里不重复。管道失效可能先于 Closed 通知。
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException || stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            reason = ex.Message;
            Trace.TraceError($"[SpiritualPivot] 总线收发已停止：{ex}");
        }
        finally
        {
            // 未送达的目标随连接作废。重连后先回读，由内核重新决定，不自动恢复输出。
            lock (_gate) { _stopped = true; _pending.Clear(); }
            foreach (var channel in _routes.Keys) _publish(new ChannelLost(channel, SteadyClock.UtcNow, reason));
        }
    }

    private Task ApplyAsync(ChannelTarget target, DateTimeOffset at, CancellationToken token)
    {
        var (station, line) = _routes[target.ChannelId];
        return CallAsync(station, at, [target.ChannelId], async device =>
        {
            try { await device.ApplyAsync(new LineTarget(line, target.OutputOn, target.Setpoints), token); }
            catch (DeviceRejectedException ex) { _publish(new ChannelRejected(target.ChannelId, at, ex.Message)); }
        }, token);
    }

    private void Publish(Station station, DateTimeOffset at, IReadOnlyList<LineSample> samples)
    {
        var byLine = samples.ToDictionary(sample => sample.Line);
        foreach (var (line, channel) in station.Channels)
            _publish(!byLine.TryGetValue(line, out var sample) ? new ChannelLost(channel, at, "设备未返回该路数据。")
                // NaN 与任何上下限比较都不成立，放进内核会让保护判断失效。
                : !sample.Values.Values.All(double.IsFinite) ? new ChannelLost(channel, at, "设备返回了无效数值。")
                : new ChannelSample(channel, at, sample.OutputOn, sample.Values));
    }

    private async Task CallAsync(Station station, DateTimeOffset at, IEnumerable<Guid> channels,
        Func<IDevice, Task> action, CancellationToken token)
    {
        try
        {
            station.Device ??= await station.Driver.AttachAsync(_pipe, station.Definition.Address, token);
            await action(station.Device);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            foreach (var channel in channels) _publish(new ChannelLost(channel, at, ex.Message));
            station.Device = null;
            await WaitForSilenceAsync(token);
            // 走到这里说明总线可用，问题在这台设备。只在状态变化时记录，避免每轮刷屏。
            if (!station.Failing) Trace.TraceWarning($"[SpiritualPivot] 设备“{station.Definition.Name}”收发失败：{ex}");
            station.Failing = true;
            return;
        }
        if (station.Failing) Trace.TraceInformation($"[SpiritualPivot] 设备“{station.Definition.Name}”已恢复。");
        station.Failing = false;
    }

    /// <summary>失败后先等总线静默，防止迟到的应答被当成后续请求的应答。</summary>
    private async Task WaitForSilenceAsync(CancellationToken token)
    {
        var buffer = new byte[256];
        var started = Stopwatch.GetTimestamp();
        var quietSince = started;
        while (Stopwatch.GetElapsedTime(quietSince) is var silent && silent < _quiet)
        {
            using var window = CancellationTokenSource.CreateLinkedTokenSource(token);
            window.CancelAfter(_quiet - silent);
            try { await _pipe.ReadAsync(buffer, window.Token); }
            // 管道自带读取超时，可能早于静默窗口到期，两者都表示这段时间没有数据。
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException && !token.IsCancellationRequested) { continue; }
            quietSince = Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(started) > RecoveryLimit) throw new IOException("总线持续有数据，无法重新同步。");
        }
    }
}
