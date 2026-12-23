using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Communication;
using SpiritualPivot.Drivers;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>延迟监测经本机 TCP 走真实连接，对端是虚拟从站。</summary>
public sealed class BusLatencyTests : IAsyncDisposable
{
    private const int ReadTimeout = 200;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentQueue<byte[]> _requests = new();
    private readonly BusDefinition _bus;
    private readonly BusCommunicationService _service;
    private volatile Func<byte, int?> _delay = _ => 0;
    private int _accepted;
    private volatile TcpClient? _client;

    public BusLatencyTests()
    {
        _listener.Start();
        _ = ServeAsync();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _bus = new BusDefinition(Guid.CreateVersion7(), "485", new TcpClientEndpoint("127.0.0.1", port), new BusTimeouts(1000, ReadTimeout, 1000));
        _service = new BusCommunicationService(new TransportFactory(), [_bus], Modules(1), TestDevices.PingAsync, TimeSpan.FromMilliseconds(30));
    }

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        _listener.Stop();
    }

    [Fact]
    public async Task ConnectedBus_ReportsReplyTime_AndOnlyReads()
    {
        _delay = _ => 40;
        Assert.Null(Status.Latency);
        await _service.ConnectAllAsync();
        var latency = await WaitAsync(item => item.Responded == 1);

        Assert.InRange(latency.Slowest!.Value.TotalMilliseconds, 35, ReadTimeout);
        Assert.False(Status.IsAcquired);
        Assert.All(_requests, request => Assert.Equal(ModbusRtu.Seal([1, 3, 0, 0, 0, 1]), request));

        await _service.DisconnectAllAsync();
        Assert.Null(Status.Latency);
    }

    [Fact]
    public async Task SilentModule_KeepsBusOpen_AndRecovers()
    {
        _delay = _ => null;
        await _service.ConnectAllAsync();
        Assert.Null((await WaitAsync(item => item is { Total: 1, Responded: 0 })).Slowest);
        Assert.Equal(BusState.Connected, Status.State);
        Assert.Equal(BusLink.TimedOut, Status.Link);

        _delay = _ => 0;
        await WaitAsync(item => item.Responded == 1);
        Assert.Equal(BusLink.Online, Status.Link);

        // 应答过再没有应答算断线，总线仍保持打开。
        _delay = _ => null;
        await WaitAsync(item => item.Responded == 0);
        Assert.Equal((BusState.Connected, BusLink.Lost), (Status.State, Status.Link));
        Assert.Equal(1, _accepted);
    }

    [Fact]
    public async Task LateReply_IsNotTakenAsTheNextAnswer()
    {
        _delay = _ => ReadTimeout + 40;
        await _service.ConnectAllAsync();
        await WaitAsync(_ => _requests.Count >= 4);
        Assert.Equal(0, Status.Latency!.Responded);
    }

    [Fact]
    public async Task SeveralModules_ReportSlowest_AndCountMissing()
    {
        _delay = station => station switch { 1 => 0, 2 => 60, _ => null };
        _service.ReloadBuses([_bus], Modules(3));
        await _service.ConnectAllAsync();
        var latency = await WaitAsync(item => item.Total == 3);
        Assert.Equal(2, latency.Responded);
        Assert.InRange(latency.Slowest!.Value.TotalMilliseconds, 55, ReadTimeout);
    }

    [Fact]
    public async Task BusWithoutModules_SendsNothing_UntilOneIsSaved()
    {
        _service.ReloadBuses([_bus], []);
        await _service.ConnectAllAsync();
        await Task.Delay(120);
        Assert.Equal(new BusLatency(null, 0, 0), Status.Latency);
        Assert.Equal(BusLink.Online, Status.Link);
        Assert.Empty(_requests);

        _service.ReloadBuses([_bus], Modules(1));
        await WaitAsync(item => item.Responded == 1);
    }

    [Fact]
    public async Task ReadTest_SharesTheConnection_WithoutReopening()
    {
        await _service.ConnectAllAsync();
        await WaitAsync(item => item.Responded == 1);
        for (var i = 0; i < 5; i++)
        {
            var result = await ReadTestAsync();
            Assert.Null(result.Error);
            Assert.Equal([1234], result.Values);
        }

        Assert.Equal(BusState.Connected, Status.State);
        Assert.Equal(1, _accepted);
    }

    [Fact]
    public async Task ReadTest_OnClosedBus_IsNotDisturbed_AndClosesAgain()
    {
        for (var i = 0; i < 5; i++)
        {
            Assert.Null((await ReadTestAsync()).Error);
            Assert.Equal(BusState.Disconnected, Status.State);
        }

        // 只有读取测试的请求，监测没有插入。
        Assert.All(_requests, request => Assert.Equal(100, request[3]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Scan_FindsStations_AndLeavesTheBusAsItWas(bool connected)
    {
        _delay = station => station is 2 or 4 ? 0 : null;
        if (connected)
        {
            await _service.ConnectAllAsync();
            await WaitAsync(item => item.Total == 1);
        }

        var library = new DriverLibrary([new PingDriver()]);
        var results = new List<ScannedAddress>();
        await ScanAsync(results, library, 5);

        Assert.Equal([1, 2, 3, 4, 5], results.Select(item => item.Station));
        Assert.Equal([2, 4], results.Where(item => item.State == ScanState.Possible).Select(item => item.Station));
        Assert.All(results.Where(item => item.State == ScanState.Possible), item => Assert.Equal("ping", Assert.Single(item.Models).Id));
        Assert.Equal(connected ? BusState.Connected : BusState.Disconnected, Status.State);
        Assert.Equal(1, _accepted);
        if (!connected) return;

        // 扫描结束后延迟监测继续工作。
        _delay = _ => 0;
        await WaitAsync(item => item.Responded == 1);
    }

    [Fact]
    public async Task Scan_CanBeStopped_AndBusIsUsableAtOnce()
    {
        _delay = _ => null;
        using var stop = new CancellationTokenSource();
        var results = new List<ScannedAddress>();
        var scanning = ScanAsync(results, new DriverLibrary([new PingDriver()]), 247, stop.Token);
        while (_requests.Count < 3) await Task.Delay(5);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scanning);
        Assert.InRange(results.Count, 1, 10);
        Assert.Equal(BusState.Disconnected, Status.State);

        _delay = _ => 0;
        Assert.Null((await ReadTestAsync()).Error);
    }

    [Fact]
    public async Task UseAsync_ReportsOpenFailure_WithoutRunningTheAction()
    {
        var failed = new TransportOpenResult(new ConnectionFailure(ConnectionErrorCode.PortNotFound, "未找到串口"));
        await using var service = ServiceWith(() => failed);
        var ran = false;
        var error = await Assert.ThrowsAsync<IOException>(() => service.Connections.UseAsync(service.GetSnapshot().Buses[0].BusId,
            _ => Task.FromResult(ran = true), default));
        Assert.Equal("未找到串口", error.Message);
        Assert.False(ran);
    }

    [Fact]
    public async Task Disconnect_WhileWaitingForReply_StopsAtOnce_AndReconnectMeasuresAgain()
    {
        _delay = _ => null;
        await _service.ConnectAllAsync();
        while (_requests.IsEmpty) await Task.Delay(5);
        Assert.True((await _service.DisconnectAllAsync()).AllSucceeded);
        Assert.Equal(BusState.Disconnected, Status.State);

        _delay = _ => 0;
        await _service.ConnectAllAsync();
        await WaitAsync(item => item.Responded == 1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task PeerCloses_IsReportedAsLost_EvenWithoutModules(int modules)
    {
        _service.ReloadBuses([_bus], Modules(modules, allowNone: true));
        await _service.ConnectAllAsync();
        await WaitAsync(item => item.Total == modules);

        _client!.Close();
        await WaitForLinkAsync(_service, BusLink.Lost);
        Assert.Equal(BusState.Faulted, Status.State);

        // 主动断开会清除断线状态。
        await _service.DisconnectAllAsync();
        Assert.Equal(BusLink.NotConnected, Status.Link);
    }

    [Fact]
    public async Task UnpluggedAdapter_IsReportedAsLost_AndMonitorStopsQuietly()
    {
        // 拔出 USB 转换器时，串口读取会抛出这类异常。
        var pipe = new UnpluggablePipe();
        await using var service = ServiceWith(() => new TransportOpenResult(pipe));
        await service.ConnectAllAsync();
        await WaitForLinkAsync(service, BusLink.Online);
        pipe.Unplugged = true;
        await WaitForLinkAsync(service, BusLink.Lost);
        var failure = service.GetSnapshot().Buses[0].Failure!;
        Assert.Equal(ConnectionErrorCode.ConnectionLost, failure.Code);
        Assert.StartsWith("连接已中断", failure.Message);
        Assert.IsType<UnauthorizedAccessException>(failure.Cause);
    }

    [Fact]
    public async Task OpenFailures_AreOccupiedOrTimedOut()
    {
        var port = new SerialEndpoint("COM3");
        await Expect(BusLink.Occupied, new UnauthorizedAccessException());
        await Expect(BusLink.TimedOut, new TimeoutException());
        await Expect(BusLink.TimedOut, new FileNotFoundException());
        await Expect(BusLink.TimedOut, new SocketException((int)SocketError.ConnectionRefused));

        async Task Expect(BusLink link, Exception error)
        {
            await using var service = ServiceWith(() => new TransportOpenResult(ConnectionFailure.FromOpen(port, error)));
            Assert.Equal(BusLink.NotConnected, service.GetSnapshot().Buses[0].Link);
            await service.ConnectAllAsync();
            Assert.Equal(link, service.GetSnapshot().Buses[0].Link);
        }
    }

    [Fact]
    public async Task ConnectAll_SkipsExcludedBus()
    {
        Assert.Empty((await _service.ConnectAllAsync(new HashSet<Guid> { _bus.Id })).Outcomes);
        Assert.Equal(BusState.Disconnected, Status.State);
        Assert.Equal(0, _accepted);
    }

    private BusStatus Status => _service.GetSnapshot().Buses[0];

    private DeviceDefinition[] Modules(int count, bool allowNone = false) => allowNone && count == 0 ? [] :
        DeviceDefinition.CreateMany(_bus.Id, TestDevices.Easy302, "PLC", station: 1, count);

    private Task<ProbeResult> ReadTestAsync() => _service.RunExclusiveAsync(_bus.Id, pipe => pipe is null
        ? PointProbe.ReadAsync(TestDevices.Drivers, _service.Connections, Modules(1)[0], TestDevices.Words, 100, 1, default)
        : PointProbe.ReadAsync(TestDevices.Drivers, pipe, Modules(1)[0], TestDevices.Words, 100, 1, default));

    private Task ScanAsync(List<ScannedAddress> results, DriverLibrary library, int to, CancellationToken token = default)
    {
        return _service.RunExclusiveAsync(_bus.Id, pipe => pipe is null
            ? _service.Connections.UseAsync(_bus.Id, RunAsync, token) : RunAsync(pipe), token);

        async Task<bool> RunAsync(IBytePipe pipe)
        {
            await foreach (var item in library.ScanAsync(pipe, 1, to, TimeSpan.FromMilliseconds(60), exclusive: true, token)) results.Add(item);
            return true;
        }
    }

    private sealed class PingDriver : DeviceLibrary.PlcDriver
    {
        public override DeviceLibrary.DriverInfo Info { get; } =
            new() { Id = "ping", Name = "ping", Vendor = "测试", Version = "1.0.0", Protocol = "modbus-rtu", MaxAddress = 247 };
        public override DeviceLibrary.PlcProfile Profile { get; } =
            new() { Areas = [new DeviceLibrary.PlcArea("D", DeviceLibrary.PointKind.Word, 1)] };

        public override async ValueTask<DeviceLibrary.Identification> IdentifyAsync(
            DeviceLibrary.IByteChannel channel, string address, CancellationToken cancellationToken)
        {
            await channel.WriteAsync(ModbusRtu.Seal([byte.Parse(address), 3, 0, 0, 0, 1]), cancellationToken);
            var reply = new byte[7];
            for (var read = 0; read < reply.Length;) read += await channel.ReadAsync(reply.AsMemory(read), cancellationToken);
            return new(DeviceLibrary.Match.Possible, "");
        }

        public override ValueTask<DeviceLibrary.IPlcDevice> OpenAsync(DeviceLibrary.IByteChannel channel, string address,
            DeviceLibrary.DeviceSettings settings, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private async Task<BusLatency> WaitAsync(Func<BusLatency, bool> done)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            if (Status.Latency is { } latency && done(latency)) return latency;
            await Task.Delay(5, limit.Token);
        }
    }

    private static async Task WaitForLinkAsync(BusCommunicationService service, BusLink link)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (service.GetSnapshot().Buses[0].Link != link) await Task.Delay(5, limit.Token);
    }

    private static BusCommunicationService ServiceWith(Func<TransportOpenResult> open) => new(new FakeFactory(open),
        [new BusDefinition(Guid.CreateVersion7(), "串口", new SerialEndpoint("COM3"))], [], TestDevices.PingAsync, TimeSpan.FromMilliseconds(30));

    private sealed class FakeFactory(Func<TransportOpenResult> open) : ITransportFactory
    {
        public ValueTask<IBytePipe> OpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<TransportOpenResult> TryOpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken) => new(open());
    }

    private sealed class UnpluggablePipe : IBytePipe
    {
        public volatile bool Unplugged;
        public CancellationToken Closed => CancellationToken.None;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Unplugged) throw new UnauthorizedAccessException("Access to the port is denied.");
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) => default;
        public ValueTask DisposeAsync() => default;
    }

    private async Task ServeAsync()
    {
        while (true)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { return; }
            Interlocked.Increment(ref _accepted);
            client.NoDelay = true;
            _client = client;
            _ = AnswerAsync(client);
        }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        using var _ = client;
        var stream = client.GetStream();
        var request = new byte[8];
        try
        {
            while (true)
            {
                await stream.ReadExactlyAsync(request);
                _requests.Enqueue([.. request]);
                if (_delay(request[0]) is not { } delay) continue;
                if (delay > 0) await Task.Delay(delay);
                await stream.WriteAsync(ModbusRtu.Seal([request[0], 3, 2, 1234 >> 8, 1234 & 0xFF]));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }
}
