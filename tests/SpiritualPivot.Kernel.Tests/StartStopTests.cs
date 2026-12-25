using SpiritualPivot.Application.Devices;
using SpiritualPivot.Functions;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>启停按点位的功能写入，参数 1 为开始，0 为停止。</summary>
public sealed class StartStopTests
{
    private static readonly DeviceDefinition Device =
        DeviceDefinition.CreateMany(Guid.CreateVersion7(), TestDevices.Smart, "PLC", station: 1, count: 1)[0];
    private static readonly PlcPoint Mode =
        new(Device.Id, "VW", 100, "设备模式", PointType.Int16, true, "", 1, "0=停止;1=运行;2=检修", 2, PointFunction.StartStop);
    private readonly VirtualPlc _plc = new();

    [Fact]
    public async Task StartAndStop_WriteOnce_AndFollowThePlc()
    {
        await using var control = StartStop.Open(_plc, Device, Mode);
        Assert.Null(control.IsStarted);
        await control.StartAsync();
        Assert.True(control.IsStarted);
        await control.StopAsync();
        Assert.False(control.IsStarted);
        Assert.Equal([new(1, "运行"), new(0, "停止")], _plc.Written);

        // 现场改成别的选项，既不算开始也不算停止。
        _plc.Value = 2;
        using var stop = new CancellationTokenSource();
        var watch = control.WatchAsync(stop.Token);
        Assert.Null(control.IsStarted);
        await stop.CancelAsync();
        await watch;
        Assert.Equal(2, _plc.Written.Count);
    }

    [Fact]
    public async Task Switch_WritesItsTriggerValues()
    {
        await using var control = StartStop.Open(_plc, Device, Mode with { Presets = "OFF:1=停机;ON:2=运行" });
        await control.StartAsync();
        Assert.True(control.IsStarted);
        await control.StopAsync();
        Assert.False(control.IsStarted);
        Assert.Equal([new(2, "运行"), new(1, "停机")], _plc.Written);
    }

    [Fact]
    public void Open_NeedsTheFunction()
    {
        Assert.Contains("不是启停", Assert.Throws<ArgumentException>(() =>
            StartStop.Open(_plc, Device, Mode with { Function = PointFunction.None })).Message);
        Assert.Contains("参数 1", Assert.Throws<ArgumentException>(() =>
            StartStop.Open(_plc, Device, Mode with { Presets = "1=复位" })).Message);
    }

    [Fact]
    public void Options_MustBelongToTheSwitch_AndDiffer()
    {
        PointPreset run = new(1, "运行"), halt = new(0, "停止");
        Assert.Throws<ArgumentException>(() => Create(new(1, "ON"), halt));
        Assert.Throws<ArgumentException>(() => Create(run, new(0, "OFF")));
        Assert.Contains("不能相同", Assert.Throws<ArgumentException>(() => Create(run, run)).Message);

        void Create(PointPreset start, PointPreset stop) => _ = new StartStop(new LatchingSwitch(_plc, Device, Mode), start, stop);
    }
}
