using System.Diagnostics;
using System.Globalization;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Functions;

/// <summary>温区设定：把设定温度写入点位。</summary>
public sealed class ZoneTemperature
{
    private readonly IPointAccess _access;
    private readonly DeviceDefinition _device;
    private readonly PlcPoint _point;

    /// <exception cref="ArgumentException">点位的功能不是温区设定。</exception>
    public ZoneTemperature(IPointAccess access, DeviceDefinition device, PlcPoint point)
    {
        if (point.Function != PointFunction.ZoneTemperature)
            throw new ArgumentException($"点位 {point.Address} 的功能不是温区设定。", nameof(point));
        if (PointFunctions.Misfit(point) is { } reason) throw new ArgumentException(reason, nameof(point));
        (_access, _device, _point) = (access, device, point);
    }

    /// <summary>写一次并读回核对，不自动重发。</summary>
    /// <param name="temperature">实际温度，按点位的倍数换算。</param>
    /// <exception cref="ArgumentException">超出范围，或倍数表示不了。</exception>
    /// <exception cref="InvalidOperationException">没有下发，如总线没有打开。</exception>
    public async Task<PointWriteResult> SetAsync(decimal temperature)
    {
        var text = temperature.ToString(CultureInfo.InvariantCulture);
        var command = PointControl.FromNumber(_point, text);
        // 取近似值会让设备按另一个温度运行。
        if (temperature % _point.Scale != 0)
            throw new ArgumentException($"点位 {_point.Address} 的倍数是 {PointTable.ScaleOf(_point)}，不能准确设定 {text}。");

        var title = $"模块“{_device.Name}”的点位 {_point.Address}“{_point.Name}”设定为 {command.Name}";
        try
        {
            var result = await _access.WriteAsync(_device, _point, command).ConfigureAwait(false);
            if (result.IsConfirmed) Trace.TraceInformation("[SpiritualPivot] {0}。", title);
            else Trace.TraceWarning("[SpiritualPivot] {0}失败：{1}", title, result.Message);
            return result;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("[SpiritualPivot] {0}失败：{1}", title, ex.Message);
            throw;
        }
    }
}
