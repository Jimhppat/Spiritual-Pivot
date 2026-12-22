using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Communication;
using SpiritualPivot.Drivers;
using SpiritualPivot.Kernel.Channels;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>用虚拟设备走完真实连接，核对硬件接入约定。新驱动的测试照此编写。</summary>
public sealed class DeviceContractTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(6);
    private static readonly IReadOnlyDictionary<Quantity, double> NoSetpoints = new Dictionary<Quantity, double>();
    private static ChannelTarget On(Guid id, double volts) => new(id, true, new Dictionary<Quantity, double> { [Quantity.Voltage] = volts });
    private static ChannelTarget Off(Guid id) => new(id, false, NoSetpoints);

    [Fact]
    public void Checksum_MatchesTheModbusReferenceFrame() =>
        Assert.Equal([0x01, 0x03, 0x00, 0x00, 0x00, 0x0A, 0xC5, 0xCD], ModbusRtu.Seal([0x01, 0x03, 0x00, 0x00, 0x00, 0x0A]));

    [Fact]
    public async Task Samples_ArriveInPhysicalUnits_KeyedOnlyByChannel_EvenWhenRepliesAreFragmented()
    {
        await using var rig = await Rig.StartAsync();
        rig.Run();
        await rig.Until(() => rig.Latest(rig.A1) is ChannelSample && rig.Latest(rig.B2) is ChannelSample);
        var sample = (ChannelSample)rig.Latest(rig.B2)!;
        Assert.False(sample.OutputOn);
        Assert.Equal(0, sample.Values[Quantity.Voltage]);
        Assert.Equal(-5.5, sample.Values[Quantity.Temperature], 3);
        Assert.Equal(ChannelPhase.Idle, rig.Phase(rig.B2));
    }

    [Fact]
    public async Task Start_WritesSetpointBeforeOutput_AndIsRunningOnlyAfterReadback()
    {
        await using var rig = await Rig.StartAsync();
        rig.Device.IgnoreOutput = true;
        rig.Run();
        await rig.Until(() => rig.Phase(rig.A1) == ChannelPhase.Idle);
        rig.Request(On(rig.A1, 12.34));
        await rig.Until(() => rig.Device.Writes.Count == 2);
        Assert.Equal([(1, 0, 1234), (1, 1, 1)], rig.Device.Writes.ToArray());
        // 设备已应答写入，但没有真正动作：不能算运行。
        await rig.Until(() => rig.Phase(rig.A1) == ChannelPhase.Mismatch);
        Assert.DoesNotContain(ChannelPhase.Running, rig.PhasesOf(rig.A1));

        rig.Device.IgnoreOutput = false;
        rig.Request(On(rig.A1, 12.34));
        await rig.Until(() => rig.Phase(rig.A1) == ChannelPhase.Running);
        Assert.Equal(12.34, ((ChannelSample)rig.Latest(rig.A1)!).Values[Quantity.Voltage], 3);
        Assert.Equal(ChannelPhase.Idle, rig.Phase(rig.A2));
    }

    [Fact]
    public async Task SilentDevice_IsLost_WithoutThrowingOrStarvingItsNeighbour_AndRecovers()
    {
        await using var rig = await Rig.StartAsync();
        rig.Device.React = (unit, _) => unit == 1 ? Reaction.Silent : Reaction.Reply;
        rig.Run();
        await rig.Until(() => rig.Reports.Count(r => r is ChannelSample && r.ChannelId == rig.B1) >= 3);
        Assert.IsType<ChannelLost>(rig.Latest(rig.A1));
        Assert.IsType<ChannelLost>(rig.Latest(rig.A2));
        Assert.False(rig.Worker.IsCompleted);
        rig.Device.React = (_, _) => Reaction.Reply;
        await rig.Until(() => rig.Phase(rig.A1) == ChannelPhase.Idle);
    }

    [Fact]
    public async Task LateReply_IsNeverAttributedToAnotherDevice()
    {
        await using var rig = await Rig.StartAsync();
        rig.Device.Units[1][4] = 4800;
        rig.Device.Units[2][4] = 500;
        rig.Device.FreezeMeasurements = true;
        var late = 0;
        rig.Device.React = (unit, function) => unit == 2 ? Reaction.Slow :
            Interlocked.Increment(ref late) % 3 == 0 ? Reaction.Late : Reaction.Reply;
        rig.Run();
        await rig.Until(() => rig.Reports.OfType<ChannelSample>().Any(s => s.ChannelId == rig.B1 && s.Values[Quantity.Voltage] != 5) ||
                              rig.Reports.Count(r => r is ChannelLost && r.ChannelId == rig.A1) >= 3 &&
                              rig.Reports.Count(r => r is ChannelSample && r.ChannelId == rig.B1) >= 3 &&
                              rig.Device.LateSent >= 3);
        Assert.All(rig.Reports.OfType<ChannelSample>().Where(s => s.ChannelId == rig.B1), s => Assert.Equal(5, s.Values[Quantity.Voltage], 3));
        Assert.All(rig.Reports.OfType<ChannelSample>().Where(s => s.ChannelId == rig.A1), s => Assert.Equal(48, s.Values[Quantity.Voltage], 3));
    }

    [Fact]
    public async Task LateReply_NeverShiftsLaterRepliesByOne()
    {
        // 静默窗口须覆盖设备最慢应答超出读取超时的部分。
        await using var rig = await Rig.StartAsync(quietMs: 180);
        var reads = 0;
        rig.Device.CountReads = true;
        rig.Device.React = (unit, _) => unit == 1 && Interlocked.Increment(ref reads) == 4 ? Reaction.Late : Reaction.Reply;
        rig.Run();
        await rig.Until(() => rig.Device.LateSent == 1 && rig.Lag.Count >= 12);
        Assert.Contains(rig.Reports, r => r is ChannelLost && r.ChannelId == rig.A1);
        Assert.All(rig.Lag, lag => Assert.Equal(0, lag));
    }

    [Fact]
    public async Task RefusedTarget_IsReportedOnce_NeverRetried_AndKeepsTheConnection()
    {
        await using var rig = await Rig.StartAsync();
        rig.Device.React = (_, function) => function == 6 ? Reaction.Refuse : Reaction.Reply;
        rig.Run();
        await rig.Until(() => rig.Phase(rig.A1) == ChannelPhase.Idle);
        rig.Request(On(rig.A1, 48));
        await rig.Until(() => rig.Phase(rig.A1) == ChannelPhase.Rejected);
        var seen = rig.Reports.Count;
        await rig.Until(() => rig.Reports.Count > seen + 12);
        Assert.Equal(1, rig.Device.WriteRequests);
        Assert.Single(rig.Reports.OfType<ChannelRejected>());
        Assert.Equal(ChannelPhase.Rejected, rig.Phase(rig.A1));
        Assert.False(rig.Worker.IsCompleted);
    }

    [Fact]
    public async Task ImpossibleOrIncompleteTarget_IsRejectedBeforeAnythingIsSent()
    {
        await using var rig = await Rig.StartAsync();
        rig.Run();
        await rig.Until(() => rig.Phase(rig.A1) == ChannelPhase.Idle);
        foreach (var target in new[] { On(rig.A1, 60.01), On(rig.A1, double.NaN), new ChannelTarget(rig.A1, true, NoSetpoints) })
        {
            var seen = rig.Reports.Count(r => r is ChannelRejected);
            rig.Request(target);
            await rig.Until(() => rig.Reports.Count(r => r is ChannelRejected) > seen);
            Assert.Equal(ChannelPhase.Rejected, rig.Phase(rig.A1));
        }
        Assert.Equal(0, rig.Device.WriteRequests);
    }

    [Fact]
    public async Task RefusedRead_IsLost_NotARejectedTarget()
    {
        await using var rig = await Rig.StartAsync();
        rig.Device.React = (unit, _) => unit == 1 ? Reaction.Refuse : Reaction.Reply;
        rig.Run();
        await rig.Until(() => rig.Latest(rig.A1) is ChannelLost && rig.Latest(rig.B1) is ChannelSample);
        Assert.Contains("设备拒绝", ((ChannelLost)rig.Latest(rig.A1)!).Reason);
        Assert.DoesNotContain(rig.Reports, r => r is ChannelRejected);
    }

    [Fact]
    public async Task Stop_OvertakesQueuedStarts_AndReplacesItsOwnStart()
    {
        await using var rig = await Rig.StartAsync();
        rig.Request(On(rig.A1, 5));
        rig.Request(On(rig.B1, 5));
        rig.Request(Off(rig.A1));
        rig.Run();
        await rig.Until(() => rig.Phase(rig.B1) == ChannelPhase.Running);
        Assert.Equal([(1, 1, 0), (2, 0, 500), (2, 1, 1)], rig.Device.Writes.ToArray());
    }

    [Fact]
    public async Task Disconnect_MarksEverythingLost_AndReconnectNeverRestoresOutputByItself()
    {
        await using var rig = await Rig.StartAsync();
        rig.Run();
        rig.Request(On(rig.A1, 5));
        await rig.Until(() => rig.Phase(rig.A1) == ChannelPhase.Running);
        rig.Device.DropConnection();
        await rig.Worker.WaitAsync(Limit);
        Assert.All(new[] { rig.A1, rig.A2, rig.B1, rig.B2 }, id =>
        {
            Assert.Equal(ChannelPhase.Lost, rig.Phase(id));
            Assert.Equal("总线已断开。", ((ChannelLost)rig.Latest(id)!).Reason);
        });
        Assert.Throws<InvalidOperationException>(() => rig.Submit(On(rig.B1, 5)));

        rig.Device.Units[1][1] = 0;
        var before = rig.Device.WriteRequests;
        await rig.ReconnectAsync();
        rig.Run();
        await rig.Until(() => rig.Phase(rig.A1) == ChannelPhase.Mismatch);
        Assert.Equal(before, rig.Device.WriteRequests);
    }

    [Fact]
    public async Task WrongModelAtAddress_IsNeverReadOrWritten()
    {
        await using var rig = await Rig.StartAsync();
        rig.Device.Units[1][DemoPsuDriver.IdentityRegister] = 0x1111;
        rig.Request(On(rig.A1, 5));
        rig.Run();
        await rig.Until(() => rig.Latest(rig.A1) is ChannelLost && rig.Latest(rig.B1) is ChannelSample);
        Assert.Contains("不是 demo-psu2", ((ChannelLost)rig.Latest(rig.A1)!).Reason);
        Assert.Equal(0, rig.Device.WriteRequests);
        Assert.DoesNotContain(rig.Reports, r => r is ChannelSample && r.ChannelId == rig.A1);
    }

    private enum Reaction { Reply, Silent, Slow, Late, Refuse }

    private sealed class Rig : IAsyncDisposable
    {
        public readonly VirtualBus Device = new();
        public readonly Guid A1 = Guid.CreateVersion7(), A2 = Guid.CreateVersion7(), B1 = Guid.CreateVersion7(), B2 = Guid.CreateVersion7();
        public readonly ConcurrentQueue<ChannelReport> Reports = new();
        /// <summary>读数落后于设备最新一次应答的次数，正常恒为 0。</summary>
        public readonly ConcurrentQueue<int> Lag = new();
        public Task Worker = Task.CompletedTask;
        private int _quietMs;
        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, ChannelState> _states = [];
        private readonly Dictionary<Guid, HashSet<ChannelPhase>> _phases = [];
        private readonly CancellationTokenSource _stop = new();
        private ConnectionManager _manager = null!;
        private BusDefinition _bus = null!;
        private BusWorker _worker = null!;

        public static async Task<Rig> StartAsync(int quietMs = 40)
        {
            var rig = new Rig { _quietMs = quietMs };
            foreach (var id in new[] { rig.A1, rig.A2, rig.B1, rig.B2 }) (rig._states[id], rig._phases[id]) = (new ChannelState(id), []);
            rig._bus = new BusDefinition(Guid.CreateVersion7(), "虚拟总线", new TcpClientEndpoint("127.0.0.1", rig.Device.Port), new BusTimeouts(2000, 150, 1000));
            rig._manager = new ConnectionManager(new TransportFactory(), [rig._bus]);
            await rig.ReconnectAsync();
            return rig;
        }

        public async Task ReconnectAsync()
        {
            for (var i = 0; ; i++)
            {
                try { await _manager.ConnectAsync(_bus.Id); break; }
                catch (InvalidOperationException) when (i < 100) { await Task.Delay(10); }
            }
            var a = new DeviceDefinition(Guid.CreateVersion7(), "电源A", _bus.Id, "demo-psu2", "1");
            var b = new DeviceDefinition(Guid.CreateVersion7(), "电源B", _bus.Id, "demo-psu2", "2");
            _worker = new BusWorker(_manager.Acquire(_bus.Id), [a, b],
                [new(A1, a.Id, 1), new(A2, a.Id, 2), new(B1, b.Id, 1), new(B2, b.Id, 2)],
                [new DemoPsuDriver()], Accept, TimeSpan.FromMilliseconds(15), TimeSpan.FromMilliseconds(_quietMs));
        }

        public void Run() => Worker = _worker.RunAsync(_stop.Token);
        public void Submit(ChannelTarget target) => _worker.Submit(target);

        // 与正式流程一致：内核先记录目标，应用层再下发。
        public void Request(ChannelTarget target)
        {
            lock (_gate) _states[target.ChannelId] = _states[target.ChannelId].Request(target, SteadyClock.UtcNow);
            _worker.Submit(target);
        }

        private void Accept(ChannelReport report)
        {
            lock (_gate)
            {
                _states[report.ChannelId] = _states[report.ChannelId].Apply(report);
                _phases[report.ChannelId].Add(PhaseCore(report.ChannelId));
            }
            if (Device.CountReads && report is ChannelSample sample && report.ChannelId == A1)
                Lag.Enqueue(Device.ReadCount - (int)Math.Round(sample.Values[Quantity.Current] * 1000));
            Reports.Enqueue(report);
        }

        private ChannelPhase PhaseCore(Guid id) =>
            _states[id].GetPhase(SteadyClock.UtcNow, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(400));
        public ChannelPhase Phase(Guid id) { lock (_gate) return PhaseCore(id); }
        public ChannelPhase[] PhasesOf(Guid id) { lock (_gate) return [.. _phases[id]]; }
        public ChannelReport? Latest(Guid id) { lock (_gate) return _states[id].Last; }

        public async Task Until(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow + Limit;
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) Assert.Fail("等待超时：" + string.Join(" | ", _states.Select(s => $"{Phase(s.Key)} {s.Value.Last}")));
                await Task.Delay(5);
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            await Worker.WaitAsync(Limit);
            await _manager.DisposeAsync();
            Device.Dispose();
        }
    }

    /// <summary>同一条总线上的两台从站，应答被拆成 1 至 3 字节的碎片。</summary>
    private sealed class VirtualBus : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly SemaphoreSlim _send = new(1, 1);
        private TcpClient? _client;
        public readonly Dictionary<byte, ushort[]> Units = new() { [1] = NewUnit(250), [2] = NewUnit(-55) };
        public readonly ConcurrentQueue<(int Unit, int Register, int Value)> Writes = new();
        public volatile Func<byte, byte, Reaction> React = (_, _) => Reaction.Reply;
        public volatile bool IgnoreOutput, FreezeMeasurements, CountReads;
        public int ReadCount, LateSent;
        public int WriteRequests;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public VirtualBus()
        {
            _listener.Start();
            _ = ServeAsync();
        }

        private static ushort[] NewUnit(short temperature)
        {
            var r = new ushort[0x101];
            r[DemoPsuDriver.IdentityRegister] = DemoPsuDriver.Identity;
            r[6] = r[14] = (ushort)temperature;
            return r;
        }

        public void DropConnection() => _client?.Client.Shutdown(SocketShutdown.Both);

        private async Task ServeAsync()
        {
            while (true)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(); } catch { return; }
                client.NoDelay = true;
                _client = client;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var request = new byte[8];
                        while (true)
                        {
                            await client.GetStream().ReadExactlyAsync(request);
                            Handle(client, request.ToArray());
                        }
                    }
                    catch { client.Dispose(); }
                });
            }
        }

        private void Handle(TcpClient client, byte[] request)
        {
            Assert.Equal(ModbusRtu.Seal(request[..6]), request);
            var (unit, function) = (request[0], request[1]);
            int register = request[2] << 8 | request[3], value = request[4] << 8 | request[5];
            var reaction = React(unit, function);
            if (function == 6) Interlocked.Increment(ref WriteRequests);
            if (reaction == Reaction.Silent) return;
            if (reaction == Reaction.Refuse) { _ = SendAsync(client, ModbusRtu.Seal([unit, (byte)(function | 0x80), 3]), 0); return; }
            var r = Units[unit];
            byte[] reply = request;
            if (function == 6)
            {
                Writes.Enqueue((unit, register, value));
                if (!(IgnoreOutput && register % 8 == 1)) r[register] = (ushort)value;
            }
            else
            {
                if (!FreezeMeasurements) foreach (var line in new[] { 0, 8 }) r[line + 4] = r[line + 1] != 0 ? r[line] : (ushort)0;
                if (CountReads && unit == 1 && value > 1) r[5] = (ushort)Interlocked.Increment(ref ReadCount);
                reply = ModbusRtu.Seal([unit, 3, (byte)(value * 2), .. Enumerable.Range(register, value).SelectMany(i => new[] { (byte)(r[i] >> 8), (byte)r[i] })]);
            }
            _ = SendAsync(client, reply, reaction switch { Reaction.Late => 260, Reaction.Slow => 100, _ => 0 });
        }

        private async Task SendAsync(TcpClient client, byte[] reply, int delay)
        {
            try
            {
                if (delay > 0) await Task.Delay(delay);
                await _send.WaitAsync();
                if (delay == 260) Interlocked.Increment(ref LateSent);
                try
                {
                    for (int i = 0, n = 1; i < reply.Length; i += n, n = n % 3 + 1)
                        await client.GetStream().WriteAsync(reply.AsMemory(i, Math.Min(n, reply.Length - i)));
                }
                finally { _send.Release(); }
            }
            catch { }
        }

        public void Dispose() { _listener.Stop(); _client?.Dispose(); }
    }
}
