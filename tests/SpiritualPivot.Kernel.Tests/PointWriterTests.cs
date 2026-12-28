using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Communication;
using SpiritualPivot.Drivers;
using SpiritualPivot.Functions;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>下发经本机 TCP 走真实连接，对端是会记住写入值的虚拟从站。</summary>
public sealed class PointWriterTests : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentDictionary<int, ushort> _memory = new();
    private readonly ConcurrentQueue<byte[]> _requests = new();
    private readonly BusDefinition _bus;
    private readonly DeviceDefinition _plc;
    private readonly PlcPoint _voltage;
    private readonly BusCommunicationService _service;
    private PointAccess Access => new(_service, TestDevices.Drivers);
    // 返回应答，为空表示不应答；默认写入并回显。
    private volatile Func<byte[], byte[]?>? _onWrite;
    private volatile bool _muteReads;

    public PointWriterTests()
    {
        _listener.Start();
        _ = ServeAsync();
        _bus = new BusDefinition(Guid.CreateVersion7(), "485",
            new TcpClientEndpoint("127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port), new BusTimeouts(1000, 250, 1000));
        _plc = DeviceDefinition.CreateMany(_bus.Id, TestDevices.Easy302, "PLC", station: 7, count: 1)[0];
        _voltage = new(_plc.Id, "D", 500, "输入电压", PointType.UInt16, true, "", 1, "0=关闭;1=110V;2=220V;3=380V");
        _service = new BusCommunicationService(new TransportFactory(), [_bus], [], TestDevices.PingAsync, TimeSpan.FromMilliseconds(30));
    }

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        _listener.Stop();
    }

    [Fact]
    public async Task Preset_IsWrittenOnce_AndReadBack()
    {
        await _service.ConnectAllAsync();
        var result = await SendAsync(_voltage, "380V");
        Assert.True(result.IsConfirmed, result.Message);
        Assert.Equal(3, _memory[500]);
        Assert.Equal([ModbusRtu.Seal([7, 6, 1, 244, 0, 3]), ModbusRtu.Seal([7, 3, 1, 244, 0, 1])], _requests);
        Assert.Equal(_requests.First(), result.Sent);
        Assert.Equal(PointReply.Accepted, result.Reply);
    }

    [Fact]
    public async Task SpacedArea_WritesItsOwnRegister_AndReadsBack()
    {
        await _service.ConnectAllAsync();
        PlcPoint point = new(_plc.Id, "VW", 336, "故障复位", PointType.Int16, true, "", 1, "0=OFF;1=ON", Step: 2);
        var result = await Access.WriteAsync(_plc with { Model = TestDevices.Smart.Id }, point, new PointPreset(1, "ON"));
        Assert.True(result.IsConfirmed, result.Message);
        Assert.Equal(1, _memory[168]);
    }

    [Theory]
    [InlineData("D", PointType.Int16, "-1=反转;0=停", "反转", 0xFFFF)]
    [InlineData("D", PointType.UInt16, "65535=全开", "全开", 0xFFFF)]
    [InlineData("M", PointType.Bit, "0=停止;1=启动", "启动", 1)]
    [InlineData("M", PointType.Bit, "0=停止;1=启动", "停止", 0)]
    public async Task EachType_WritesTheRawValue(string area, PointType type, string presets, string choice, int expected)
    {
        await _service.ConnectAllAsync();
        _memory[20] = 9;
        var result = await SendAsync(new(_plc.Id, area, 20, "名", type, true, "", 1, presets), choice);
        Assert.True(result.IsConfirmed, result.Message);
        Assert.Equal(expected, _memory[20]);
    }

    [Theory]
    [InlineData(PointType.Int16, "0.1", "25", 250, "25.0")]
    [InlineData(PointType.Int16, "0.1", " -5.5 ", -55, "-5.5")]
    [InlineData(PointType.Int16, "0.1", "3276.7", 32767, "3276.7")]
    [InlineData(PointType.UInt16, "1", "65535", 65535, "65535")]
    [InlineData(PointType.UInt16, "2.5", "7.5", 3, "7.5")]
    [InlineData(PointType.Int16, "0.1", "25.04", 250, "25.0")]
    [InlineData(PointType.Int16, "0.1", "25.05", 251, "25.1")]
    [InlineData(PointType.Int16, "0.1", "3276.8", null, "-3276.8 至 3276.7")]
    [InlineData(PointType.UInt16, "1", "-1", null, "0 至 65535")]
    [InlineData(PointType.Int16, "1", "", null, "应为")]
    [InlineData(PointType.Int16, "1", "二十", null, "应为")]
    [InlineData(PointType.Int16, "0.1", "79228162514264337593543950335", null, "应为")]
    public void Number_IsDividedByTheScale_AndCheckedAgainstTheType(PointType type, string scale, string text, int? raw, string expected)
    {
        PlcPoint point = new(_plc.Id, "D", 1, "设定", type, true, "", decimal.Parse(scale, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Empty(PointControl.OptionsOf(point));
        if (raw is { } value)
        {
            var command = PointControl.FromNumber(point, text);
            Assert.Equal(new PointPreset(value, expected), command);
            Assert.True(PointControl.Allows(point, command));
        }
        else Assert.Contains(expected, Assert.Throws<ArgumentException>(() => PointControl.FromNumber(point, text)).Message);
    }

    [Fact]
    public async Task PointsWithoutPresets_SendNumbersAndSwitches_But32BitCannotSend()
    {
        await _service.ConnectAllAsync();
        PlcPoint temperature = new(_plc.Id, "D", 502, "设定温度", PointType.Int16, true, "", 0.1m);
        var result = await Access.WriteAsync(_plc, temperature, PointControl.FromNumber(temperature, "-12.5"));
        Assert.True(result.IsConfirmed, result.Message);
        Assert.Equal(unchecked((ushort)-125), _memory[502]);

        PlcPoint start = new(_plc.Id, "M", 10, "启动", PointType.Bit, true, "");
        Assert.Equal(["ON", "OFF"], PointControl.OptionsOf(start).Select(option => option.Name));
        result = await Access.WriteAsync(_plc, start, PointControl.OptionsOf(start)[0]);
        Assert.True(result.IsConfirmed, result.Message);
        Assert.Equal(1, _memory[10]);

        Assert.False(PointControl.Supports(temperature with { Type = PointType.Float }));
        Assert.False(PointControl.Supports(temperature with { CanWrite = false }));
        // 名称与数值对不上，说明不是按这份点位表换算的。
        Assert.False(PointControl.Allows(temperature, new(250, "250")));
    }

    [Fact]
    public async Task Failures_SayWhetherItTookEffect_AndNeverResend()
    {
        await _service.ConnectAllAsync();
        _memory[500] = 1;
        await Expect("没有执行。", request => ModbusRtu.Seal([request[0], 0x86, 3]));
        await Expect("已应答，但读回的是“110V”", request => request);
        await Expect("没有正常应答，读回的是“110V”，没有生效", _ => null);
        // 执行了但应答丢失，读回一致就算成功。
        _onWrite = request => { Store(request); return null; };
        var late = await SendAsync(_voltage, "220V");
        Assert.True(late.IsConfirmed, late.Message);
        Assert.Equal(PointReply.Missing, late.Reply);
        Assert.Equal(4, _requests.Count(request => request[1] == 6));

        _muteReads = true;
        await Expect("不确定有没有执行", _ => null);
        _onWrite = null;
        Assert.Contains("已应答，但没有读回来", (await SendAsync(_voltage, "380V")).Message);
        Assert.Equal(6, _requests.Count(request => request[1] == 6));

        async Task Expect(string reason, Func<byte[], byte[]?> onWrite)
        {
            _onWrite = onWrite;
            var result = await SendAsync(_voltage, "380V");
            Assert.False(result.IsConfirmed);
            Assert.Contains(reason, result.Message);
        }
    }

    [Fact]
    public async Task NothingIsSent_WhenTheBusIsClosedOrThePresetIsNotInTheTable()
    {
        Assert.Contains("总线没有打开", (await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(_voltage, "380V"))).Message);
        await _service.ConnectAllAsync();
        await Refuse(_voltage, new(9, "未知"));
        await Refuse(_voltage, new(3, "改名前"));
        await Refuse(_voltage with { CanWrite = false }, new(3, "380V"));
        await Refuse(_voltage with { Number = 8000 }, new(3, "380V"));
        Assert.Empty(_requests);

        Task Refuse(PlcPoint point, PointPreset preset) => Assert.ThrowsAsync<InvalidOperationException>(() =>
            Access.WriteAsync(_plc, point, preset));
    }

    [Fact]
    public async Task BusyBus_GivesUp_InsteadOfActingLater()
    {
        await _service.ConnectAllAsync();
        var release = new TaskCompletionSource<bool>();
        var other = _service.RunExclusiveAsync(_bus.Id, _ => release.Task);
        Assert.Contains("总线正忙，没有下发", (await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(_voltage, "380V"))).Message);
        release.SetResult(true);
        await other;
        await Task.Delay(100);
        Assert.Empty(_requests);
    }

    /// <summary>等总线静默时断开，原因要用中文说清楚。</summary>
    [Fact]
    public async Task BusClosedBeforeSending_SaysSo_AndSendsNothing()
    {
        await _service.ConnectAllAsync();
        var write = SendAsync(_voltage, "380V");
        await _service.DisconnectBusAsync(_bus.Id);
        Assert.Equal("没有下发，总线已断开。", (await Assert.ThrowsAsync<InvalidOperationException>(() => write)).Message);

        await _service.ConnectBusAsync(_bus.Id);
        var read = Access.ReadAsync(_plc, [_voltage], _ => true, CancellationToken.None);
        await _service.DisconnectBusAsync(_bus.Id);
        Assert.Equal("总线已断开，读取没有完成。", (await Assert.ThrowsAsync<InvalidOperationException>(() => read)).Message);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task WriteFailedBeforeFirstByteSent_OnClosedPipe_ThrowsNotSentDisconnect()
    {
        var pipe = new FailBeforeWritePipe();
        var service = new SinglePipeService(pipe);
        var access = new PointAccess(service, TestDevices.Drivers);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            access.WriteAsync(_plc, _voltage, PointPresets.Of(_voltage)[0]));
        Assert.Equal("没有下发，总线已断开。", ex.Message);
    }

    private sealed class FailBeforeWritePipe : IBytePipe
    {
        private readonly CancellationTokenSource _closed = new();
        public CancellationToken Closed => _closed.Token;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            _closed.Cancel();
            throw new ObjectDisposedException(nameof(FailBeforeWritePipe));
        }

        public ValueTask DisposeAsync() { _closed.Cancel(); return ValueTask.CompletedTask; }
    }

    private sealed class SinglePipeService(IBytePipe pipe) : IBusCommunicationService
    {
        public IConnectionManager Connections => throw new NotSupportedException();
        public event Action<CommunicationSnapshot>? StateChanged { add { } remove { } }
        public CommunicationSnapshot GetSnapshot() => throw new NotSupportedException();
        public void ReloadBuses(IEnumerable<BusDefinition> buses, IEnumerable<DeviceDefinition>? devices = null) => throw new NotSupportedException();
        public Task<CommunicationBatchResult> ConnectAllAsync(IReadOnlySet<Guid>? exclude = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CommunicationBatchResult> DisconnectAllAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ConnectionResult> ConnectBusAsync(Guid busId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DisconnectBusAsync(Guid busId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T> RunExclusiveAsync<T>(Guid busId, Func<IBytePipe?, Task<T>> action, CancellationToken cancellationToken = default) => action(pipe);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>开关功能经真实连接写入、读取，断线后恢复。</summary>
    [Fact]
    public async Task Switch_WritesOnce_FollowsThePlc_AndRecovers()
    {
        PlcPoint point = new(_plc.Id, "VW", 100, "设备启动", PointType.Int16, true, "", 1, "0=OFF;1=ON", Step: 2);
        await using var power = new LatchingSwitch(Access, _plc with { Model = TestDevices.Smart.Id }, point, TimeSpan.FromMilliseconds(20));
        using var stop = new CancellationTokenSource();
        // 总线还没打开就开始读，打开后自己恢复。
        var watch = power.WatchAsync(stop.Token);
        await _service.ConnectAllAsync();
        await WaitForAsync("OFF");

        var result = await power.SetAsync(power.Options[1]);
        Assert.True(result.IsConfirmed, result.Message);
        Assert.Equal(1, _memory[50]);
        await WaitForAsync("ON");
        // PLC 自己改了值，也能看到。
        _memory[50] = 0;
        await WaitForAsync("OFF");
        _muteReads = true;
        await WaitForAsync(null);
        _muteReads = false;
        await WaitForAsync("OFF");
        Assert.Single(_requests, request => request[1] == 6);

        await stop.CancelAsync();
        await watch;
        Assert.Null(power.Current);

        Task WaitForAsync(string? name) => WaitUntilAsync(() => power.Current?.Name == name);
    }

    [Fact]
    public async Task KeepAliveSwitch_RepeatsOnTheRealConnection_UntilTurnedOff()
    {
        await _service.ConnectAllAsync();
        PlcPoint point = new(_plc.Id, "M", 10, "启动", PointType.Bit, true, "");
        var (on, off) = (PointControl.OptionsOf(point)[0], PointControl.OptionsOf(point)[1]);
        await using var power = new KeepAliveSwitch(Access, _plc, point, off, TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(30));
        Assert.True((await power.SetAsync(on)).IsConfirmed);
        await WaitUntilAsync(() => Writes() >= 3);
        Assert.True((await power.SetAsync(off)).IsConfirmed);
        var count = Writes();
        await Task.Delay(300);
        Assert.Equal(count, Writes());
        Assert.Equal(0, _memory[10]);

        int Writes() => _requests.Count(request => request[1] == 6);
    }

    /// <summary>复位经真实连接写 ON 再写 OFF，失败时说明原因。</summary>
    [Fact]
    public async Task Reset_PulsesOnTheRealConnection_AndExplainsFailures()
    {
        PlcPoint point = new(_plc.Id, "D", 336, "故障复位", PointType.Int16, true, "", 1, "0=OFF;1=ON", Function: PointFunction.Reset);
        await using var reset = Reset.Open(Access, _plc, point, TimeSpan.FromMilliseconds(50));
        Assert.Contains("总线没有打开", (await Assert.ThrowsAsync<InvalidOperationException>(() => reset.RunAsync())).Message);
        await _service.ConnectAllAsync();
        Assert.True((await reset.RunAsync()).IsConfirmed);
        Assert.Equal([1, 0], Writes());

        // 应答了但没有写进去，不算成功，仍要写 OFF。
        _requests.Clear();
        _onWrite = request => request;
        await Refuse("读回的是“OFF”");
        Assert.Equal([1, 0], Writes());

        // 被拒绝时没有写进去，不用写 OFF。
        _requests.Clear();
        _onWrite = request => ModbusRtu.Seal([request[0], 0x86, 3]);
        await Refuse("没有执行。");
        Assert.Equal([1], Writes());

        int[] Writes() => [.. _requests.Where(request => request[1] == 6).Select(request => (int)request[5])];

        async Task Refuse(string reason)
        {
            var result = await reset.RunAsync();
            Assert.False(result.IsConfirmed);
            Assert.Contains(reason, result.Message);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(10, limit.Token);
    }

    private Task<PointWriteResult> SendAsync(PlcPoint point, string name) => Access.WriteAsync(_plc, point, PointPresets.Of(point).Single(preset => preset.Name == name));

    private void Store(byte[] request) => _memory[request[2] << 8 | request[3]] = (ushort)(request[4] << 8 | request[5]);

    private byte[]? Answer(byte[] request)
    {
        if (request[1] == 6)
        {
            if (_onWrite is { } custom) return custom(request);
            Store(request);
            return request;
        }

        if (_muteReads) return null;
        var value = _memory.GetValueOrDefault(request[2] << 8 | request[3]);
        return ModbusRtu.Seal([request[0], 3, 2, (byte)(value >> 8), (byte)value]);
    }

    private async Task ServeAsync()
    {
        TcpClient client;
        try { client = await _listener.AcceptTcpClientAsync(); }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { return; }
        using (client)
        {
            client.NoDelay = true;
            try
            {
                while (true)
                {
                    var request = new byte[8];
                    await client.GetStream().ReadExactlyAsync(request);
                    _requests.Enqueue(request);
                    if (Answer(request) is { } reply) await client.GetStream().WriteAsync(reply);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }
    }
}
