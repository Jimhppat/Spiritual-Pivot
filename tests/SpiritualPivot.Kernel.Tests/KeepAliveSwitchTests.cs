using SpiritualPivot.Application.Devices;
using SpiritualPivot.Functions;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>定时重复写的开关，对端是记住写入值的虚拟 PLC。</summary>
public sealed class KeepAliveSwitchTests
{
    private static readonly DeviceDefinition Device =
        DeviceDefinition.CreateMany(Guid.CreateVersion7(), TestDevices.Smart, "PLC", station: 1, count: 1)[0];
    private static readonly PlcPoint Point =
        new(Device.Id, "VW", 100, "设备启动", PointType.Int16, true, "", 1, "0=OFF;1=ON", Step: 2);
    private static readonly PointPreset Off = new(0, "OFF"), On = new(1, "ON");
    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(20), Long = TimeSpan.FromSeconds(30);
    private readonly VirtualPlc _plc = new();

    [Fact]
    public void Parameters_AreChecked()
    {
        Assert.Contains("没有选项", Refuse(new(2, "关闭"), Period, Long));
        Assert.Contains("重复间隔", Refuse(Off, TimeSpan.Zero, Long));
        Assert.Contains("失联时限", Refuse(Off, Period, Period));

        string Refuse(PointPreset off, TimeSpan period, TimeSpan limit) =>
            Assert.Throws<ArgumentException>(() => new KeepAliveSwitch(_plc, Device, Point, off, period, limit)).Message;
    }

    [Fact]
    public async Task On_IsRepeated_AndOffIsWrittenOnce()
    {
        await using var power = Create(Long);
        await power.SetAsync(On);
        await WaitForWritesAsync(4);
        Assert.Equal(On, power.Current);
        await power.SetAsync(Off);
        await AssertNoMoreWritesAsync();
        Assert.Equal(Off, power.Current);
        Assert.Equal(Off, _plc.Written[^1]);
        Assert.Single(_plc.Written, Off);
    }

    [Fact]
    public async Task ShortOutage_ResumesByItself()
    {
        await using var power = Create(Long);
        await power.SetAsync(On);
        _plc.IsOnline = false;
        await UntilAsync(() => power.Current is null);
        var count = _plc.Written.Count;
        _plc.IsOnline = true;
        await WaitForWritesAsync(count + 2);
        Assert.Equal(On, power.Current);
    }

    /// <summary>超过时限后恢复通讯，也要重新操作才会写。</summary>
    [Fact]
    public async Task LongOutage_StopsForGood_UntilSetAgain()
    {
        await using var power = Create(TimeSpan.FromMilliseconds(300));
        await power.SetAsync(On);
        _plc.IsOnline = false;
        await Task.Delay(700);
        Assert.Null(power.Current);
        _plc.IsOnline = true;
        await AssertNoMoreWritesAsync();

        var count = _plc.Written.Count;
        await power.SetAsync(On);
        await WaitForWritesAsync(count + 3);
    }

    [Fact]
    public async Task ValueChangedInThePlc_IsNotOverwritten()
    {
        await using var power = Create(Long);
        await power.SetAsync(On);
        await WaitForWritesAsync(2);
        // 断线期间被改掉，恢复后也不能写回去。
        _plc.IsOnline = false;
        await UntilAsync(() => power.Current is null);
        _plc.Value = 0;
        _plc.IsOnline = true;
        await UntilAsync(() => power.Current == Off);
        await AssertNoMoreWritesAsync();
        Assert.Equal(0, _plc.Value);
    }

    [Fact]
    public async Task Off_WaitsForTheRepeatInProgress_InsteadOfBeingRefused()
    {
        await using var power = Create(Long);
        await power.SetAsync(On);
        var hold = new TaskCompletionSource();
        _plc.Hold = hold.Task;
        var count = _plc.Written.Count;
        await WaitForWritesAsync(count + 1);
        var off = power.SetAsync(Off);
        await Task.Delay(50);
        // 两次写入不能重叠；先放行再断言，失败时不会卡住。
        var before = _plc.Written;
        hold.SetResult();
        Assert.DoesNotContain(Off, before);
        Assert.True((await off).IsConfirmed);
        await AssertNoMoreWritesAsync();
        Assert.Equal(0, _plc.Value);
    }

    [Fact]
    public async Task UnconfirmedOn_IsNotRepeated()
    {
        await using var power = Create(Long);
        _plc.IsOnline = false;
        Assert.False((await power.SetAsync(On)).IsConfirmed);
        _plc.IsOnline = true;
        await AssertNoMoreWritesAsync();
    }

    [Fact]
    public async Task Dispose_StopsRepeating_AndLeavesThePlcAlone()
    {
        var power = Create(Long);
        await power.SetAsync(On);
        await WaitForWritesAsync(2);
        await power.DisposeAsync();
        await AssertNoMoreWritesAsync();
        Assert.DoesNotContain(Off, _plc.Written);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => power.SetAsync(On));

        // 切换途中关闭，写完后也不开始重复。
        var other = Create(Long);
        var hold = new TaskCompletionSource();
        _plc.Hold = hold.Task;
        var set = other.SetAsync(On);
        await other.DisposeAsync();
        hold.SetResult();
        await set;
        await AssertNoMoreWritesAsync();
    }

    [Fact]
    public async Task SlowButConfirmedRenew_DoesNotFalselyKillKeepAlive()
    {
        await using var power = Create(TimeSpan.FromMilliseconds(80));
        await power.SetAsync(On);

        // 模拟单次续期写耗时超过 _limit，但最终读回确认成功，不能误判失联停止。
        var slowWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _plc.Hold = slowWrite.Task;
        await WaitForWritesAsync(2);
        await Task.Delay(120);
        _plc.Hold = Task.CompletedTask;
        slowWrite.SetResult();

        var afterSlow = _plc.Written.Count;
        await WaitForWritesAsync(afterSlow + 2);
        Assert.Equal(On, power.Current);
    }

    private KeepAliveSwitch Create(TimeSpan limit) => new(_plc, Device, Point, Off, Period, limit);

    private async Task AssertNoMoreWritesAsync()
    {
        var count = _plc.Written.Count;
        await Task.Delay(200);
        Assert.Equal(count, _plc.Written.Count);
    }

    private Task WaitForWritesAsync(int count) => UntilAsync(() => _plc.Written.Count >= count);

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(5, limit.Token);
    }
}
