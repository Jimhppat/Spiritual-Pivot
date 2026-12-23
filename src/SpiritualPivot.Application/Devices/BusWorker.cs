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
                    DateTimeOffset at;
                    while (TakeNext(out at) is { } target) await ApplyAsync(target, at, stop.Token);
                    await CallAsync(station, at, station.Channels.Values,
                        async device => Publish(station, at, await device.ReadAsync(stop.Token)), stop.Token);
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
            var next = _pending.Values.MinBy(target => target.OutputOn);
            if (next is not null) _pending.Remove(next.ChannelId);
            return next;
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
            if (!station.Failing) Trace.TraceWarning($"[SpiritualPivot] 设备“{station.Definition.Name}”收发失败：{ex}");
            station.Failing = true;
            return;
        }

        if (station.Failing) Trace.TraceInformation($"[SpiritualPivot] 设备“{station.Definition.Name}”已恢复。");
        station.Failing = false;
    }

    private async Task WaitForSilenceAsync(CancellationToken token)
    {
        var buffer = new byte[256];
        var started = _time.GetTimestamp();
        var quietSince = started;
        while (_time.GetElapsedTime(quietSince) is var silent && silent < _quiet)
        {
            using var window = CancellationTokenSource.CreateLinkedTokenSource(token);
            window.CancelAfter(_quiet - silent);
            try { await _pipe.ReadAsync(buffer, window.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException && !token.IsCancellationRequested) { continue; }

            quietSince = _time.GetTimestamp();
            if (_time.GetElapsedTime(started) > _recoveryLimit) throw new IOException("总线持续有数据，无法重新同步。");
        }
    }
}
