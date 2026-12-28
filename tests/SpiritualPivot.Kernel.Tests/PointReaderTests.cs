using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Communication;
using SpiritualPivot.Drivers;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>按点位表读取经本机 TCP 走真实连接，对端是虚拟从站。</summary>
public sealed class PointReaderTests : IAsyncDisposable
{
    private static readonly PointArea[] Areas = [TestDevices.Words, TestDevices.Bits];
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentQueue<(int Start, int Count)> _requests = new();
    private readonly BusDefinition _bus;
    private readonly DeviceDefinition _plc;
    private readonly BusCommunicationService _service;
    private PointAccess Access => new(_service, TestDevices.Drivers);
    // 默认每个编号的值就是编号本身。
    private volatile Func<int, int, byte[]?> _answer = (start, count) => Values(start, count);
    private volatile int _delay;

    public PointReaderTests()
    {
        _listener.Start();
        _ = ServeAsync();
        _bus = new BusDefinition(Guid.CreateVersion7(), "485",
            new TcpClientEndpoint("127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port), new BusTimeouts(1000, 250, 1000));
        _plc = DeviceDefinition.CreateMany(_bus.Id, TestDevices.Easy302, "PLC", station: 7, count: 1)[0];
        // 不让识别请求混进来，便于核对发出的请求。
        _service = new BusCommunicationService(new TransportFactory(), [_bus], [], TestDevices.PingAsync, TimeSpan.FromMilliseconds(30));
    }

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        _listener.Stop();
    }

    [Fact]
    public void Plan_MergesNeighbours_AndSplitsAtGapsAndLimits()
    {
        PlcPoint[] points =
        [
            Point("D", 300), Point("D", 1), Point("M", 5, PointType.Bit), Point("D", 2, PointType.Float), Point("D", 20), Point("D", 38),
            Point("X", 1), Point("D", 7999, PointType.Float), .. Enumerable.Range(0, 70).Select(i => Point("D", 1000 + i * 2, PointType.Float))
        ];
        var blocks = PointReading.Plan(points, Areas, 125);
        // D2 的浮点占到 D3，与 D20 隔 16 个可以合并；D38 隔 17 个就分开。
        Assert.Equal([("D", 1, 20), ("D", 38, 1), ("D", 300, 1), ("D", 1000, 124), ("D", 1124, 16), ("M", 5, 1)],
            blocks.Select(block => (block.Area.Name, block.Start, block.Count)));
        // 驱动不支持的点位跳过。
        Assert.Equal(points.Length - 2, blocks.Sum(block => block.Points.Count));
        Assert.Empty(PointReading.Plan([], Areas, 125));
    }

    [Theory]
    [InlineData(PointType.Int16, "0.1", new[] { 300 }, "30.0")]
    [InlineData(PointType.Int16, "0.1", new[] { 0xFFF6 }, "-1.0")]
    [InlineData(PointType.UInt16, "0.1", new[] { 0xFFF6 }, "6552.6")]
    [InlineData(PointType.Int16, "1", new[] { 25 }, "25")]
    [InlineData(PointType.Int16, "2.5", new[] { 3 }, "7.5")]
    [InlineData(PointType.Bit, "1", new[] { 1 }, "ON")]
    [InlineData(PointType.Bit, "1", new[] { 0 }, "OFF")]
    [InlineData(PointType.Float, "0.1", new[] { 0x41F0, 0 }, "0x41F0 0000")]
    public void RawValue_IsMultiplied_AndUnknownWordOrderStaysRaw(PointType type, string scale, int[] raw, string expected)
    {
        var point = Point("D", 0, type) with { Scale = decimal.Parse(scale, System.Globalization.CultureInfo.InvariantCulture) };
        Assert.Equal(expected, PointReading.TextOf(point, [.. raw.Select(value => (ushort)value)]));
    }

    [Theory]
    [InlineData(PointType.UInt16, "0=关闭;1=110V;3=380V", 3, "380V")]
    [InlineData(PointType.UInt16, "0=关闭;1=110V", 3, "3（未定义）")]
    [InlineData(PointType.Int16, "-1=故障", 0xFFFF, "故障")]
    [InlineData(PointType.UInt16, "65535=全开", 0xFFFF, "全开")]
    [InlineData(PointType.Bit, "0=停止;1=启动", 1, "启动")]
    [InlineData(PointType.Bit, "1=启动", 0, "0（未定义）")]
    public void PresetName_ReplacesTheNumber(PointType type, string presets, int raw, string expected) =>
        Assert.Equal(expected, PointReading.TextOf(Point("D", 0, type) with { Presets = presets }, [(ushort)raw]));

    [Fact]
    public async Task OpenBus_ReadsEachPointFromItsOwnNumber()
    {
        await _service.ConnectAllAsync();
        var (error, texts) = await ReadAsync(Point("D", 300) with { Scale = 0.1m }, Point("D", 10), Point("D", 7), Point("M", 1, PointType.Bit));
        Assert.Null(error);
        Assert.Equal([("D7", "7"), ("D10", "10"), ("D300", "30.0"), ("M1", "ON")],
            texts.OrderBy(item => item.Point.Area).ThenBy(item => item.Point.Number).Select(item => (item.Point.Address, item.Text!)));
        Assert.Equal([(7, 4), (300, 1), (1, 1)], _requests);
        Assert.Equal(BusState.Connected, _service.GetSnapshot().Buses[0].State);
    }

    [Fact]
    public void Plan_CountsPointsNotNumbers_WhenTheAreaIsSpaced()
    {
        PlcPoint[] points = [Vw(100), Vw(102), Vw(104, PointType.Float), Vw(140), Vw(176), .. Enumerable.Range(0, 130).Select(i => Vw(1000 + i * 2))];
        // VW104 的浮点占到 VW106，与 VW140 隔 16 个字可以合并；VW176 隔 17 个就分开。
        Assert.Equal([(100, 21), (176, 1), (1000, 125), (1250, 5)],
            PointReading.Plan(points, [TestDevices.Vw], 125).Select(block => (block.Start, block.Count)));
    }

    [Fact]
    public async Task SpacedArea_ReadsEachPointFromItsOwnRegister()
    {
        await _service.ConnectAllAsync();
        var texts = new List<PointSample>();
        Assert.Null(await Access.ReadAsync(_plc with { Model = TestDevices.Smart.Id }, [Vw(358), Vw(372), Vw(100)],
            part => { texts.AddRange(part); return true; }, default));
        // 虚拟从站每个寄存器的值就是寄存器编号，应为 VW 编号的一半。
        Assert.Equal([("VW100", "50"), ("VW358", "179"), ("VW372", "186")], texts.Select(item => (item.Point.Address, item.Text!)));
        Assert.Equal([(50, 1), (179, 8)], _requests);
    }

    [Fact]
    public async Task ClosedBus_IsNotOpened()
    {
        Assert.Contains("总线没有打开", (await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(Point("D", 1)))).Message);
        Assert.Empty(_requests);
        Assert.Equal(BusState.Disconnected, _service.GetSnapshot().Buses[0].State);
    }

    [Fact]
    public async Task RejectedBlock_DoesNotStopTheOthers_ButSilenceEndsTheRound()
    {
        await _service.ConnectAllAsync();
        PlcPoint[] points = [Point("D", 0), Point("D", 100), Point("D", 200)];
        _answer = (start, count) => start == 100 ? [7, 0x83, 2] : Values(start, count);
        var (error, texts) = await ReadAsync(points);
        Assert.StartsWith("D100 起 1 个没有读到", error);
        Assert.Contains("拒绝", error);
        Assert.Equal(["0", null, "200"], texts.Select(item => item.Text));

        _requests.Clear();
        _answer = (start, count) => start == 100 ? null : Values(start, count);
        (error, texts) = await ReadAsync(points);
        Assert.Contains("没有应答", error);
        Assert.Equal(["0", null, null], texts.Select(item => item.Text));
        Assert.Equal([0, 100], _requests.Select(request => request.Start));

        _answer = (start, count) => Values(start, count);
        Assert.Null((await ReadAsync(points)).Error);
    }

    [Fact]
    public async Task LateReply_IsNotTakenAsAnotherPointsValue()
    {
        await _service.ConnectAllAsync();
        _delay = 330;
        Assert.Contains("没有应答", (await ReadAsync(Point("D", 111))).Error);
        _delay = 0;
        // 上一次的应答在这一轮开始后才到。
        var (error, texts) = await ReadAsync(Point("D", 222));
        Assert.Null(error);
        Assert.Equal("222", Assert.Single(texts).Text);
    }

    [Fact]
    public async Task Round_EndsEarly_WhenTheReaderIsNoLongerInterested()
    {
        await _service.ConnectAllAsync();
        await Access.ReadAsync(_plc, [Point("D", 0), Point("D", 100)], _ => false, default);
        Assert.Single(_requests);
    }

    [Fact]
    public async Task ShortReply_ReturnsError_InsteadOfThrowingIndexOutOfRange()
    {
        await _service.ConnectAllAsync();
        // 请求 D10..D11（2 个字），虚拟从站故意只返回 1 个字。
        _answer = (start, _) => Values(start, 1);
        var (error, texts) = await ReadAsync(Point("D", 10), Point("D", 11));
        Assert.NotNull(error);
        Assert.All(texts, sample => Assert.Null(sample.Text));
    }

    private async Task<(string? Error, List<PointSample> Texts)> ReadAsync(params PlcPoint[] points)
    {
        var texts = new List<PointSample>();
        var error = await Access.ReadAsync(_plc, points, part => { texts.AddRange(part); return true; }, default);
        return (error, texts);
    }

    private PlcPoint Point(string area, int number, PointType type = PointType.Int16) =>
        new(_plc?.Id ?? Guid.Empty, area, number, $"{area}{number}", type, false, "");

    private PlcPoint Vw(int number, PointType type = PointType.Int16) => Point("VW", number, type) with { Step = 2 };

    private static byte[] Values(int start, int count) =>
        [7, 3, (byte)(count * 2), .. Enumerable.Range(start, count).SelectMany(value => new[] { (byte)(value >> 8), (byte)value })];

    private async Task ServeAsync()
    {
        TcpClient client;
        try { client = await _listener.AcceptTcpClientAsync(); }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { return; }
        using (client)
        {
            client.NoDelay = true;
            var request = new byte[8];
            try
            {
                while (true)
                {
                    await client.GetStream().ReadExactlyAsync(request);
                    var (start, count) = (request[2] << 8 | request[3], request[4] << 8 | request[5]);
                    _requests.Enqueue((start, count));
                    if (_answer(start, count) is not { } reply) continue;
                    if (_delay > 0) await Task.Delay(_delay);
                    await client.GetStream().WriteAsync(ModbusRtu.Seal(reply));
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }
    }
}
