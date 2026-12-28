using SpiritualPivot.Application.Devices;
using SpiritualPivot.Functions;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>复位写 ON 确认后写 OFF，信号不能停在 ON。</summary>
public sealed class ResetTests
{
    private static readonly DeviceDefinition Device =
        DeviceDefinition.CreateMany(Guid.CreateVersion7(), TestDevices.Smart, "PLC", station: 1, count: 1)[0];
    private static readonly PlcPoint Fault =
        new(Device.Id, "VW", 336, "故障复位", PointType.Int16, true, "", 1, "0=OFF;1=ON", 2, PointFunction.Reset);
    private static readonly PointPreset On = new(1, "ON"), Off = new(0, "OFF");
    private readonly VirtualPlc _plc = new();

    [Fact]
    public async Task On_IsConfirmed_ThenOffIsWritten()
    {
        Assert.Null(await RunAsync(Fault));
        Assert.Equal([On, Off], _plc.Written);
        Assert.Equal(0, _plc.Value);
    }

    /// <summary>读回不是 ON 就不算成功，但 OFF 照样要写。</summary>
    [Fact]
    public async Task OnNotConfirmed_IsAFailure_ButOffIsStillWritten()
    {
        _plc.ClearsItself = true;
        Assert.Equal("PLC 已应答", await RunAsync(Fault));
        Assert.Equal([On, Off], _plc.Written);
    }

    [Fact]
    public async Task Bit_WithoutPresets_IsAlsoReleased()
    {
        Assert.Null(await RunAsync(new(Device.Id, "M", 1, "复位", PointType.Bit, true, "", Function: PointFunction.Reset)));
        Assert.Equal([On, Off], _plc.Written);
    }

    [Fact]
    public async Task SignalLeftAtOne_IsReleasedFirst_SoThePlcSeesAnEdge()
    {
        _plc.Value = 1;
        Assert.Null(await RunAsync(Fault));
        Assert.Equal([Off, On, Off], _plc.Written);
    }

    /// <summary>触发值可以是任意数，负数也能认出信号已停住。</summary>
    [Theory]
    [InlineData("1=OFF;2=ON", 2, 1)]
    [InlineData("0=OFF;-1=ON", -1, 0)]
    public async Task TriggerValues_ComeFromTheSwitch(string presets, int on, int off)
    {
        _plc.Value = on;
        Assert.Null(await RunAsync(Fault with { Presets = presets }));
        Assert.Equal([new(off, "OFF"), new(on, "ON"), new(off, "OFF")], _plc.Written);
    }

    [Fact]
    public async Task Signal_IsHeldBeforeRelease()
    {
        var run = Reset.Open(_plc, Device, Fault, TimeSpan.FromMilliseconds(300)).RunAsync();
        Assert.Equal([On], _plc.Written);
        Assert.False(run.IsCompleted);
        Assert.True((await run).IsConfirmed);
        Assert.Equal([On, Off], _plc.Written);
    }

    [Fact]
    public async Task UnreadablePoint_SendsNothing()
    {
        _plc.IsOnline = false;
        Assert.Contains("没有下发，读不到点位", await RunAsync(Fault));
        Assert.Empty(_plc.Written);
    }

    /// <summary>信号只发一次，OFF 最多试三次。</summary>
    [Fact]
    public async Task LostAnswer_IsUncertain_AndTheSignalIsNotResent()
    {
        var hold = new TaskCompletionSource();
        _plc.Hold = hold.Task;
        var run = RunAsync(Fault);
        _plc.IsOnline = false;
        hold.SetResult();
        var error = await run;
        Assert.Contains("没有写回“OFF”，可能还停在“ON”", error);
        Assert.Equal([On, Off, Off, Off], _plc.Written);
    }

    /// <summary>复位途中释放，要等 OFF 写完，之后不再下发。</summary>
    [Fact]
    public async Task Dispose_WaitsForOff()
    {
        var reset = Reset.Open(_plc, Device, Fault, TimeSpan.FromMilliseconds(200));
        var run = reset.RunAsync();
        Assert.Equal([On], _plc.Written);
        await reset.DisposeAsync();
        Assert.Equal([On, Off], _plc.Written);
        Assert.True((await run).IsConfirmed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => reset.RunAsync());
        Assert.Equal(2, _plc.Written.Count);
    }

    [Fact]
    public async Task SecondRun_IsRefused_UntilTheFirstFinishes()
    {
        await using var reset = Reset.Open(_plc, Device, Fault, TimeSpan.FromMilliseconds(100));
        var run = reset.RunAsync();
        Assert.Contains("还没有完成", (await Assert.ThrowsAsync<InvalidOperationException>(() => reset.RunAsync())).Message);
        await run;
        Assert.Equal([On, Off], _plc.Written);
    }

    [Fact]
    public void Open_NeedsTheFunction()
    {
        Assert.Contains("不是复位信号", Assert.Throws<ArgumentException>(() =>
            Reset.Open(_plc, Device, Fault with { Function = PointFunction.None })).Message);
        Assert.Contains("参数 1", Assert.Throws<ArgumentException>(() =>
            Reset.Open(_plc, Device, Fault with { Presets = "0=OFF" })).Message);
        Assert.Contains("没有 OFF", Assert.Throws<ArgumentException>(() =>
            Reset.Open(_plc, Device, Fault with { Presets = "1=心跳复位" })).Message);
    }

    /// <returns>没有成功的原因，成功时为空。</returns>
    private async Task<string?> RunAsync(PlcPoint point)
    {
        await using var reset = Reset.Open(_plc, Device, point, TimeSpan.Zero);
        try { return await reset.RunAsync() is { IsConfirmed: false } result ? result.Message : null; }
        catch (InvalidOperationException ex) { return ex.Message; }
    }
}
