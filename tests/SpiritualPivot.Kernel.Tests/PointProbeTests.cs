using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Communication;
using SpiritualPivot.Drivers;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>读取测试经本机 TCP 走真实连接，对端是一台虚拟从站。</summary>
public sealed class PointProbeTests : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentQueue<byte[]> _requests = new();
    private readonly BusDefinition _bus;
    private readonly DeviceDefinition _plc;
    private readonly ConnectionManager _manager;
    private volatile Func<byte[], byte[]> _answer = request => Values(request, [.. Enumerable.Range(0, request[5]).Select(i => (ushort)(1234 + i))]);

    public PointProbeTests()
    {
        _listener.Start();
        _ = ServeAsync();
        _bus = new BusDefinition(Guid.CreateVersion7(), "485", new TcpClientEndpoint("127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port), new BusTimeouts(1000, 250, 1000));
        _plc = DeviceDefinition.CreateMany(_bus.Id, TestDevices.Easy302, "PLC", station: 7, count: 1)[0];
        _manager = new ConnectionManager(new TransportFactory(), [_bus]);
    }

    public async ValueTask DisposeAsync()
    {
        await _manager.DisposeAsync();
        _listener.Stop();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadsWithoutWriting_AndLeavesTheBusAsItWas(bool connected)
    {
        if (connected) await _manager.ConnectAsync(_bus.Id);
        var state = connected ? BusState.Connected : BusState.Disconnected;
        for (var i = 0; i < 3; i++)
        {
            var result = await ReadAsync(100, 2);
            Assert.Null(result.Error);
            Assert.Equal([1234, 1235], result.Values);
            Assert.Equal(new BusSnapshot(_bus.Id, state, false, 0, null, null, false), _manager.GetSnapshot(_bus.Id) with { Generation = 0 });
        }
        // 从站 7，功能码 3，从 D100 起读 2 个。
        Assert.Equal(3, _requests.Count);
        Assert.All(_requests, request => Assert.Equal(ModbusRtu.Seal([7, 3, 0, 100, 0, 2]), request));
    }

    [Fact]
    public async Task LargestRequest_IsReadInOneReply()
    {
        var result = await ReadAsync(TestDevices.Words.Count - 125, 125);
        Assert.Equal(125, result.Values.Count);
        Assert.Equal(255, result.Received.Length);
    }

    [Fact]
    public async Task EachFailure_NamesWhatToCheck_AndFreesTheBus()
    {
        await Expect("没有应答", _ => [], received: 0);
        await Expect("不是有效的应答", _ => [0xF8, 0x00, 0x78, 0xE0]);
        await Expect("不是有效的应答", request => Values(request, 1)[..4]);
        await Expect("不是有效的应答", request => { var reply = Values(request, 1); reply[^1] ^= 0x20; return reply; });
        await Expect("线路已经通了", request => ModbusRtu.Seal([request[0], 0x83, 2]));

        async Task Expect(string reason, Func<byte[], byte[]> answer, int? received = null)
        {
            _answer = answer;
            var result = await ReadAsync(0, 1);
            Assert.Contains(reason, result.Error);
            Assert.Empty(result.Values);
            Assert.Equal(8, result.Sent.Length);
            if (received is { } count) Assert.Equal(count, result.Received.Length); else Assert.NotEmpty(result.Received);
            Assert.Equal(BusState.Disconnected, _manager.GetSnapshot(_bus.Id).State);
        }
    }

    [Fact]
    public async Task MissingPort_SaysWhichPortsThisComputerHas()
    {
        var serial = new SerialEndpoint("COM199");
        Assert.EndsWith("这台电脑现在有 COM5、COM12。请检查设备连接或修改串口号。", ConnectionFailure.MissingPort(serial, available: ["COM5", "COM12"]).Message);
        Assert.Contains("没有任何串口", ConnectionFailure.MissingPort(serial, available: []).Message);

        var bus = new BusDefinition(Guid.CreateVersion7(), "串口", serial);
        await using var manager = new ConnectionManager(new TransportFactory(), [bus]);
        var result = await PointProbe.ReadAsync(TestDevices.Drivers, manager, _plc with { BusId = bus.Id }, TestDevices.Words, 0, 1, default);
        var ports = System.IO.Ports.SerialPort.GetPortNames();
        Assert.StartsWith("未找到串口 COM199，", result.Error);
        Assert.All(ports.DefaultIfEmpty("没有任何串口"), name => Assert.Contains(name, result.Error));
        Assert.Empty(result.Sent);
    }

    [Fact]
    public async Task InvalidRange_IsRefusedBeforeOpeningTheBus()
    {
        foreach (var (start, count) in new[] { (-1, 1), (0, 0), (0, 126), (7999, 2), (8000, 1), (int.MaxValue, int.MaxValue) })
            await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(start, count));
        await Assert.ThrowsAsync<ArgumentException>(() => PointProbe.ReadAsync(TestDevices.Drivers, _manager, _plc with { Model = "gone" }, TestDevices.Words, 0, 126, default));
        Assert.Equal(0, _manager.GetSnapshot(_bus.Id).Generation);
    }

    [Fact]
    public async Task Cancel_StopsWaitingAndFreesTheBus()
    {
        _answer = _ => [];
        // 读取超时远长于取消，提前结束只可能是取消生效。
        var patient = new BusDefinition(_bus.Id, _bus.Name, _bus.Endpoint, new BusTimeouts(5000, 30000, 5000));
        await using var manager = new ConnectionManager(new TransportFactory(), [patient]);
        using var cancel = new CancellationTokenSource();
        var started = Stopwatch.GetTimestamp();
        var read = PointProbe.ReadAsync(TestDevices.Drivers, manager, _plc, TestDevices.Words, 0, 1, cancel.Token);
        while (_requests.IsEmpty) await Task.Delay(1);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        Assert.InRange(Stopwatch.GetElapsedTime(started).TotalSeconds, 0, 10);
        Assert.Equal(BusState.Disconnected, manager.GetSnapshot(_bus.Id).State);
    }

    [Fact]
    public async Task BusAlreadyInUse_IsReported_WithoutDisturbingItsUser()
    {
        await _manager.ConnectAsync(_bus.Id);
        await using var other = _manager.Acquire(_bus.Id);
        Assert.Contains("已有读写会话", (await ReadAsync(0, 1)).Error);
        Assert.Equal([1234], await new ModbusRtu(other, 7).ReadAsync(0, 1, default));
    }

    [Fact]
    public async Task Bits_AreReturnedAsZeroOrOne()
    {
        _answer = request => Values(request, 0, 7, 0);
        var result = await PointProbe.ReadAsync(TestDevices.Drivers, _manager, _plc, TestDevices.Bits, 10, 3, default);
        Assert.Null(result.Error);
        Assert.Equal([0, 1, 0], result.Values);
    }

    [Fact]
    public async Task BusClosedWhileReading_IsExplained_InsteadOfThrown()
    {
        _answer = _ => [];
        await _manager.ConnectAsync(_bus.Id);
        await using var pipe = _manager.Acquire(_bus.Id);
        var reading = PointProbe.ReadAsync(TestDevices.Drivers, pipe, _plc, TestDevices.Words, 0, 1, default);
        while (_requests.IsEmpty) await Task.Delay(1);
        await _manager.DisconnectAsync(_bus.Id);
        Assert.Contains("总线已断开", (await reading).Error);
    }

    [Fact]
    public void Areas_ComeFromTheDriver()
    {
        Assert.Equal([TestDevices.Words, TestDevices.Bits], TestDevices.Drivers.AreasOf(_plc));
        Assert.Empty(TestDevices.Drivers.AreasOf(_plc with { Model = "gone" }));
    }

    private Task<ProbeResult> ReadAsync(int start, int count) => PointProbe.ReadAsync(TestDevices.Drivers, _manager, _plc, TestDevices.Words, start, count, default);

    private static byte[] Values(byte[] request, params ushort[] values) =>
        ModbusRtu.Seal([request[0], 3, (byte)(values.Length * 2), .. values.SelectMany(value => new[] { (byte)(value >> 8), (byte)value })]);

    private async Task ServeAsync()
    {
        while (true)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(); } catch { return; }
            client.NoDelay = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    var request = new byte[8];
                    while (true)
                    {
                        await client.GetStream().ReadExactlyAsync(request);
                        _requests.Enqueue([.. request]);
                        await client.GetStream().WriteAsync(_answer(request));
                    }
                }
                catch { client.Dispose(); }
            });
        }
    }
}
