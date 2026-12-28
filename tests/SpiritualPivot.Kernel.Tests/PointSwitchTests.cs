using SpiritualPivot.Application.Devices;
using SpiritualPivot.Functions;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>开关的共同能力和写一次的开关，读写时机由测试控制。</summary>
public sealed class PointSwitchTests
{
    private static readonly DeviceDefinition Plc =
        DeviceDefinition.CreateMany(Guid.CreateVersion7(), TestDevices.Smart, "PLC", station: 1, count: 1)[0];
    private static readonly PlcPoint Start =
        new(Plc.Id, "VW", 100, "设备启动", PointType.Int16, true, "", 1, "0=OFF;1=ON", Step: 2);
    private static readonly PointPreset Off = new(0, "OFF"), On = new(1, "ON");
    private readonly Access _access = new();

    [Fact]
    public void Options_ComeFromThePointTable_WithAnyCount()
    {
        Assert.Equal([Off, On], Create(Start).Options);
        Assert.Equal(3, Create(Start with { Presets = "0=关闭;1=110V;2=220V" }).Options.Count);
        Assert.Equal(["ON", "OFF"], Create(new(Plc.Id, "M", 1, "启动", PointType.Bit, true, "")).Options.Select(option => option.Name));
        Assert.Contains("没有配置点表", Assert.Throws<ArgumentException>(() => Create(Start with { Presets = "" })).Message);
        Assert.Contains("不能下发", Assert.Throws<ArgumentException>(() => Create(Start with { CanWrite = false })).Message);
    }

    [Fact]
    public async Task ConfirmedWrite_ShowsTheOption_AndNotifiesOnce()
    {
        var power = Create(Start);
        var changes = 0;
        power.Changed += () => changes++;
        Assert.Null(power.Current);
        await power.SetAsync(On);
        await power.SetAsync(On);
        Assert.Equal(On, power.Current);
        Assert.Equal(1, changes);
        Assert.Equal([On, On], _access.Written);
    }

    [Fact]
    public async Task FailedWrite_IsUnknown_ButUnsentWriteKeepsTheState()
    {
        var power = Create(Start);
        await power.SetAsync(On);
        _access.Write = () => throw new InvalidOperationException("总线正忙，没有下发。");
        await Assert.ThrowsAsync<InvalidOperationException>(() => power.SetAsync(Off));
        Assert.Equal(On, power.Current);

        _access.Write = () => Task.FromResult(new PointWriteResult(false, PointReply.Missing, "不确定有没有执行", [], []));
        Assert.False((await power.SetAsync(Off)).IsConfirmed);
        Assert.Null(power.Current);

        _access.Write = Access.Confirm;
        await power.SetAsync(On);
        _access.Write = () => throw new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => power.SetAsync(Off));
        Assert.Null(power.Current);
    }

    [Fact]
    public async Task SecondWrite_IsRefused_UntilTheFirstFinishes()
    {
        var power = Create(Start);
        var reply = new TaskCompletionSource<PointWriteResult>();
        _access.Write = () => reply.Task;
        var first = power.SetAsync(On);
        Assert.Contains("还没有完成", (await Assert.ThrowsAsync<InvalidOperationException>(() => power.SetAsync(Off))).Message);
        reply.SetResult(await Access.Confirm());
        await first;
        _access.Write = Access.Confirm;
        await power.SetAsync(Off);
        Assert.Equal([On, Off], _access.Written);
    }

    /// <summary>写入前或写入中开始的读取，结果都不能盖掉新状态。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadOverlappingAWrite_IsDiscarded(bool startsDuringWrite)
    {
        var power = Create(Start);
        TaskCompletionSource<ushort?> oldValue = new(), newValue = new();
        var reply = new TaskCompletionSource<PointWriteResult>();
        _access.Write = () => reply.Task;
        _access.Reads.Enqueue(oldValue.Task);
        _access.Reads.Enqueue(newValue.Task);
        using var stop = new CancellationTokenSource();

        var write = startsDuringWrite ? power.SetAsync(On) : null;
        var watch = power.WatchAsync(stop.Token);
        write ??= power.SetAsync(On);
        reply.SetResult(await Access.Confirm());
        await write;
        List<PointPreset?> seen = [];
        power.Changed += () => seen.Add(power.Current);
        oldValue.SetResult(0);
        // 第二轮已经开始，说明第一轮的结果处理完了。
        await _access.WaitForReadsAsync(2);
        Assert.Equal(On, power.Current);
        Assert.Empty(seen);

        await stop.CancelAsync();
        newValue.SetResult(1);
        await watch;
        Assert.Null(power.Current);
    }

    [Fact]
    public async Task Watching_ShowsUnknown_WhenUnreadableOrUndefined_AndGoesOn()
    {
        var power = Create(Start);
        List<string?> seen = [];
        power.Changed += () => seen.Add(power.Current?.Name);
        foreach (var read in new[]
        {
            Task.FromResult<ushort?>(1), Task.FromResult<ushort?>(null), Task.FromResult<ushort?>(0),
            Task.FromException<ushort?>(new InvalidOperationException("总线没有打开")), Task.FromResult<ushort?>(1),
            Task.FromException<ushort?>(new OperationCanceledException()), Task.FromResult<ushort?>(0), Task.FromResult<ushort?>(9)
        }) _access.Reads.Enqueue(read);
        using var stop = new CancellationTokenSource();
        var watch = power.WatchAsync(stop.Token);
        await _access.WaitForReadsAsync(9);
        await stop.CancelAsync();
        await watch;
        Assert.Equal(["ON", null, "OFF", null, "ON", null, "OFF", null], seen);
        Assert.Empty(_access.Written);
    }

    [Fact]
    public async Task ValidationSubscriberIsolationAndPulseDisposeInCallback_StaySafe()
    {
        Assert.Contains("读取间隔", Assert.Throws<ArgumentException>(() => new LatchingSwitch(_access, Plc, Start, TimeSpan.Zero)).Message);
        Assert.Contains("保持时间", Assert.Throws<ArgumentException>(() =>
            new PulseSwitch(_access, Plc, Start, On, Off, TimeSpan.FromMilliseconds(-1))).Message);

        // 订阅者抛异常不影响已确认的 SetAsync 与持续 WatchAsync。
        await using var latching = Create(Start);
        var goodNotified = 0;
        latching.Changed += () => throw new InvalidOperationException("界面回调异常");
        latching.Changed += () => Interlocked.Increment(ref goodNotified);
        Assert.True((await latching.SetAsync(On)).IsConfirmed);
        Assert.Equal(1, goodNotified);

        _access.Reads.Enqueue(Task.FromResult<ushort?>(0));
        using var stop = new CancellationTokenSource();
        var watch = latching.WatchAsync(stop.Token);
        await _access.WaitForReadsAsync(2);
        await stop.CancelAsync();
        await watch;
        Assert.True(goodNotified >= 2);

        // PulseSwitch 在 Changed 回调内触发 DisposeAsync 不得死锁，且等待 OFF 完成。
        var plc = new VirtualPlc();
        var pulse = new PulseSwitch(plc, Plc, Start, On, Off, TimeSpan.FromMilliseconds(20));
        Task? disposeTask = null;
        pulse.Changed += () => disposeTask ??= pulse.DisposeAsync().AsTask();
        var result = await pulse.SetAsync(On).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(result.IsConfirmed);
        Assert.NotNull(disposeTask);
        await disposeTask!.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal([On, Off], plc.Written);
    }

    [Fact]
    public async Task PulseSwitch_TimeoutDuringOffWrite_RetriesAndCompletes()
    {
        var offAttempts = 0;
        _access.Reads.Enqueue(Task.FromResult<ushort?>(0));
        _access.Write = () =>
        {
            if (_access.Written[^1] == Off && ++offAttempts == 1)
                return Task.FromException<PointWriteResult>(new TimeoutException("写超时"));
            return Access.Confirm();
        };

        await using var pulse = new PulseSwitch(_access, Plc, Start, On, Off, TimeSpan.Zero);
        var result = await pulse.SetAsync(On).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(result.IsConfirmed);
        Assert.Equal([On, Off, Off], _access.Written);
    }

    private PointSwitch Create(PlcPoint point) => new LatchingSwitch(_access, Plc, point, TimeSpan.FromMilliseconds(1));

    private sealed class Access : IPointAccess
    {
        private int _reads;

        public Queue<Task<ushort?>> Reads { get; } = [];
        public List<PointPreset> Written { get; } = [];
        public Func<Task<PointWriteResult>> Write { get; set; } = Confirm;

        public static Task<PointWriteResult> Confirm() => Task.FromResult(new PointWriteResult(true, PointReply.Accepted, "读回一致", [], []));

        public async Task WaitForReadsAsync(int count)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (Volatile.Read(ref _reads) < count) await Task.Delay(5, limit.Token);
        }

        // 安排好的读完后一直等到取消。
        public async Task<string?> ReadAsync(DeviceDefinition device, IReadOnlyList<PlcPoint> points,
            Func<IReadOnlyList<PointSample>, bool> report, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            if (!Reads.TryDequeue(out var read)) await Task.Delay(Timeout.Infinite, cancellationToken);
            var value = await read!;
            report([new(points[0], value is { } raw ? [raw] : null)]);
            return value is null ? "没有应答" : null;
        }

        public Task<PointWriteResult> WriteAsync(DeviceDefinition device, PlcPoint point, PointPreset command)
        {
            Written.Add(command);
            return Write();
        }
    }
}
