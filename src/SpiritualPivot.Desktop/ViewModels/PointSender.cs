using Serilog.Events;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Drivers;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>按点位表下发，每次的结果都留下记录。</summary>
internal sealed class PointSender(ConnectionPageViewModel connections)
{
    /// <returns>是否读回一致，以及给用户看的结果。</returns>
    public async Task<(bool Confirmed, string Text)> SendAsync(DeviceDefinition device, PlcPoint point, PointPreset command)
    {
        var target = $"{point.Address}“{point.Name}”下发“{command.Name}”（{command.Value}）";
        PointWriteResult result;
        try { result = await PointWriter.WriteAsync(connections.ServiceFor(device), connections.Drivers, device, point, command); }
        catch (InvalidOperationException ex)
        {
            result = new(false, ex is ObjectDisposedException ? "没有下发，总线已断开。" : ex.Message, [], []);
        }

        AppLog.For("连接").Write(result.IsConfirmed ? LogEventLevel.Information : LogEventLevel.Warning,
            "模块“{Module}”{Target}：{Result}。发送 {Sent}，收到 {Received}", device.Name, target, result.Message.TrimEnd('。'),
            Hex(result.Sent), Hex(result.Received));
        AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, result.IsConfirmed ? BlackBoxSeverity.Info : BlackBoxSeverity.Warning,
            "Point.Sent", $"模块“{device.Name}”{target}：{result.Message}", device.Id, device.Name);
        return (result.IsConfirmed, $"{target}：{result.Message}");
    }

    private static string Hex(byte[] bytes) => bytes.Length == 0 ? "无" : Convert.ToHexString(bytes);
}
