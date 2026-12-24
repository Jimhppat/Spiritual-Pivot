using SpiritualPivot.Application.Devices;
using SpiritualPivot.Functions;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>温区设定按倍数换算后写一次。</summary>
public sealed class ZoneTemperatureTests
{
    private static readonly DeviceDefinition Device =
        DeviceDefinition.CreateMany(Guid.CreateVersion7(), TestDevices.Smart, "PLC", station: 1, count: 1)[0];
    private static readonly PlcPoint Point =
        new(Device.Id, "VW", 300, "温度设定", PointType.Int16, true, "", 0.1m, "", 2, PointFunction.ZoneTemperature);
    private readonly VirtualPlc _plc = new();

    [Theory]
    [InlineData("85", "0.1", 850)]
    [InlineData("85.5", "0.1", 855)]
    [InlineData("-5.50", "0.1", -55)]
    [InlineData("85", "1", 85)]
    [InlineData("90", "10", 9)]
    public async Task Temperature_IsDividedByTheScale_AndWrittenOnce(string temperature, string scale, int raw)
    {
        var result = await Open(Point with { Scale = Number(scale) }).SetAsync(Number(temperature));
        Assert.True(result.IsConfirmed);
        Assert.Equal(raw, Assert.Single(_plc.Written).Value);
    }

    [Theory]
    [InlineData("85", "10", "不能准确设定 85")]
    [InlineData("85.55", "0.1", "不能准确设定 85.55")]
    [InlineData("4000", "0.1", "-3276.8 至 3276.7")]
    public async Task ImpreciseOrOutOfRange_IsNotWritten(string temperature, string scale, string reason)
    {
        var zone = Open(Point with { Scale = Number(scale) });
        Assert.Contains(reason, (await Assert.ThrowsAsync<ArgumentException>(() => zone.SetAsync(Number(temperature)))).Message);
        Assert.Empty(_plc.Written);
    }

    [Fact]
    public async Task UnansweredWrite_IsReported_AndNotRepeated()
    {
        _plc.IsOnline = false;
        Assert.False((await Open(Point).SetAsync(85)).IsConfirmed);
        Assert.Single(_plc.Written);
    }

    [Fact]
    public void Point_NeedsTheFunction()
    {
        Assert.Contains("不是温区设定", Assert.Throws<ArgumentException>(() => Open(Point with { Function = PointFunction.None })).Message);
        Assert.Contains("只能用于读写", Assert.Throws<ArgumentException>(() => Open(Point with { CanWrite = false })).Message);
    }

    private ZoneTemperature Open(PlcPoint point) => new(_plc, Device, point);

    private static decimal Number(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
}
