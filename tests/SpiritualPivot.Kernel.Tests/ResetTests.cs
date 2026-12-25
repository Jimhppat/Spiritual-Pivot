using SpiritualPivot.Application.Devices;
using SpiritualPivot.Functions;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>复位按点表决定要不要写回 0，信号不能停在 1。</summary>
public sealed class ResetTests
{
    private static readonly DeviceDefinition Device =
        DeviceDefinition.CreateMany(Guid.CreateVersion7(), TestDevices.Smart, "PLC", station: 1, count: 1)[0];
    private static readonly PlcPoint Fault =
        new(Device.Id, "VW", 336, "故障复位", PointType.Int16, true, "", 1, "0=OFF;1=ON", 2, PointFunction.Reset);
    private static readonly PlcPoint Heartbeat = Fault with { Number = 122, Name = "心跳时间复位", Presets = "1=心跳复位" };
    private static readonly PointPreset On = new(1, "ON"), Off = new(0, "OFF");
    private readonly VirtualPlc _plc = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithZero_GoesBackToZero_EvenIfThePlcClearsItself(bool clearsItself)
    {
        _plc.ClearsItself = clearsItself;
        Assert.Null(await RunAsync(Fault));
        Assert.Equal([On, Off], _plc.Written);
        Assert.Equal(0, _plc.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutZero_WritesOnce(bool clearsItself)
    {
        _plc.ClearsItself = clearsItself;
        Assert.Null(await RunAsync(Heartbeat));
        Assert.Equal([new(1, "心跳复位")], _plc.Written);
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
        Assert.Null(await run);
        Assert.Equal([On, Off], _plc.Written);
    }

    [Fact]
    public async Task UnreadablePoint_SendsNothing()
    {
        _plc.IsOnline = false;
        Assert.Contains("没有复位，读不到点位", await RunAsync(Fault));
        Assert.Empty(_plc.Written);
    }

    /// <summary>信号只发一次，写回 0 最多试三次。</summary>
    [Fact]
    public async Task LostAnswer_IsUncertain_AndTheSignalIsNotResent()
    {
        var hold = new TaskCompletionSource();
        _plc.Hold = hold.Task;
        var run = RunAsync(Fault);
        _plc.IsOnline = false;
        hold.SetResult();
        var error = await run;
        Assert.Contains("不确定有没有复位", error);
        Assert.Contains("可能还停在“ON”", error);
        Assert.Equal([On, Off, Off, Off], _plc.Written);
    }

    [Fact]
    public async Task LostAnswer_WithoutZero_WritesOnlyOnce()
    {
        _plc.IsOnline = false;
        Assert.Contains("不确定有没有复位", await RunAsync(Heartbeat));
        Assert.Single(_plc.Written);
    }

    [Fact]
    public void Open_NeedsTheFunction()
    {
        Assert.Contains("不是复位信号", Assert.Throws<ArgumentException>(() =>
            Reset.Open(_plc, Device, Fault with { Function = PointFunction.None })).Message);
        Assert.Contains("参数 1", Assert.Throws<ArgumentException>(() =>
            Reset.Open(_plc, Device, Fault with { Presets = "0=OFF" })).Message);
    }

    private Task<string?> RunAsync(PlcPoint point) => Reset.Open(_plc, Device, point, TimeSpan.Zero).RunAsync();
}
