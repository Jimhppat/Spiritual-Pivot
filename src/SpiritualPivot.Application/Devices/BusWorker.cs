using System.Diagnostics;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Application.Devices;

/// <summary>单总线串行轮询与目标下发调度器。</summary>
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

    private static readonly TimeSpan DefaultRecoveryLimit = TimeSpan.FromSeconds(5);
    private readonly IBytePipe _pipe;
    private readonly Action<ChannelReport> _publish;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _quiet;
    private readonly TimeSpan _recoveryLimit;
    private readonly TimeProvider _time;
    private readonly List<Station> _stations = [];
    private readonly Dictionary<Guid, (Station Station, int Line)> _routes = [];
    private readonly Dictionary<Guid, ChannelTarget> _pending = [];
    private readonly SemaphoreSlim _wake = new(0);
    private readonly Lock _gate = new();
    private bool _stopped;

    public BusWorker(IBytePipe pipe, IEnumerable<DeviceDefinition> devices, IEnumerable<ChannelBinding> bindings,
        IEnumerable<IDeviceDriver> drivers, Action<ChannelReport> publish, TimeSpan interval, TimeSpan quiet,
        TimeProvider? timeProvider = null, TimeSpan? recoveryLimit = null)
    {
        (_pipe, _publish, _interval, _quiet) = (pipe, publish, interval, quiet);
        _time = timeProvider ?? TimeProvider.System;
        _recoveryLimit = recoveryLimit ?? DefaultRecoveryLimit;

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

        _stations.RemoveAll(station => station.Channels.Count == 0);
    }

    /// <summary>返回本总线已绑定的通道标识集合。</summary>
    internal IReadOnlyCollection<Guid> BoundChannels => _routes.Keys;

    /// <summary>每通道仅保留最新目标，覆盖未送达旧目标。</summary>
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

    /// <summary>运行至断线或取消，退出前报告全通道失联。</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _pipe.Closed);
        var reason = "总线已断开。";
        try
        {
            while (true)
            {
                foreach (var station in _stations)
                {
                    var applied = 0;
                    while (applied++ < _routes.Count && TakeNext(out var targetAt) is { } target)
                        await ApplyAsync(target, targetAt, stop.Token);
                    await CallAsync(station, station.Channels.Values, async device =>
                    {
                        // 回读时间戳须取自本次读取开始前，防止在途旧读数误证实新目标。
                        var readAt = SteadyClock.UtcNow;
                        Publish(station, readAt, await device.ReadAsync(stop.Token));
                    }, stop.Token);
                }

                await _wake.WaitAsync(_interval, stop.Token);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException || stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            reason = ex.Message;
            Trace.TraceError($"[SpiritualPivot] 总线收发已停止：{ex}");
        }
        finally
        {
            lock (_gate) { _stopped = true; _pending.Clear(); }
            foreach (var channel in _routes.Keys) _publish(new ChannelLost(channel, SteadyClock.UtcNow, reason));
        }
    }

    private ChannelTarget? TakeNext(out DateTimeOffset at)
    {
        lock (_gate)
        {
            at = SteadyClock.UtcNow;
            ChannelTarget? next = null;
            foreach (var target in _pending.Values)
            {
                if (!target.OutputOn) { next = target; break; }
                next ??= target;
            }
            if (next is not null) _pending.Remove(next.ChannelId);
            return next;
        }
    }

    private Task ApplyAsync(ChannelTarget target, DateTimeOffset at, CancellationToken token)
    {
        var (station, line) = _routes[target.ChannelId];
        return CallAsync(station, [target.ChannelId], async device =>
        {
            try { await device.ApplyAsync(new LineTarget(line, target.OutputOn, target.Setpoints), token); }
            catch (DeviceRejectedException ex) { _publish(new ChannelRejected(target.ChannelId, at, ex.Message)); }
        }, token);
    }

    private void Publish(Station station, DateTimeOffset at, IReadOnlyList<LineSample> samples)
    {
        var byLine = new Dictionary<int, LineSample?>(samples.Count);
        foreach (var sample in samples)
            byLine[sample.Line] = byLine.ContainsKey(sample.Line) ? null : sample;

        foreach (var (line, channel) in station.Channels)
        {
            if (!byLine.TryGetValue(line, out var sample))
                _publish(new ChannelLost(channel, at, "设备未返回该路数据。"));
            else if (sample is null)
                _publish(new ChannelLost(channel, at, "设备返回了重复路号数据。"));
            else if (!sample.Values.Values.All(double.IsFinite))
                _publish(new ChannelLost(channel, at, "设备返回了无效数值。"));
            else
                _publish(new ChannelSample(channel, at, sample.OutputOn, sample.Values));
        }
    }

    private async Task CallAsync(Station station, IEnumerable<Guid> channels,
        Func<IDevice, Task> action, CancellationToken token)
    {
        try
        {
            station.Device ??= await station.Driver.AttachAsync(_pipe, station.Definition.Address, token);
            await action(station.Device);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            var failedAt = SteadyClock.UtcNow;
            foreach (var channel in channels) _publish(new ChannelLost(channel, failedAt, ex.Message));
            station.Device = null;
            await BusSilence.WaitAsync(_pipe, _quiet, _recoveryLimit, _time, token);
            if (!station.Failing) Trace.TraceWarning($"[SpiritualPivot] 设备“{station.Definition.Name}”收发失败：{ex}");
            station.Failing = true;
            return;
        }

        if (station.Failing) Trace.TraceInformation($"[SpiritualPivot] 设备“{station.Definition.Name}”已恢复。");
        station.Failing = false;
    }
}
