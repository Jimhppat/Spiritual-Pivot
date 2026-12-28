using Serilog.Events;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.Auth;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>按点位表下发，每次的结果都留下记录。</summary>
/// <param name="role">当前账号的角色，未登录时为空。</param>
internal sealed class PointSender(ConnectionPageViewModel connections, Func<UserRole?> role)
{
    /// <summary>当前账号可以下发这个点位。</summary>
    public bool Allows(PlcPoint point) => PointFunctions.Allows(point, role());

    /// <returns>是否读回一致，以及给用户看的结果。</returns>
    public async Task<(bool Confirmed, string Text)> SendAsync(DeviceDefinition device, PlcPoint point, PointPreset command)
    {
        var target = $"{point.Address}“{point.Name}”下发“{command.Name}”（{command.Value}）";
        PointWriteResult result;
        try
        {
            // 选择内容期间账号可能已经切换。
            if (!Allows(point)) throw new InvalidOperationException(
                $"没有下发，需要{UserRoleInfo.LabelOf(PointFunctions.RoleFor(point)!.Value)}及以上的账号。");
            result = await connections.PointsFor(device).WriteAsync(device, point, command);
        }
        catch (InvalidOperationException ex)
        {
            result = new(false, PointReply.NotSent, ex.Message, [], []);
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
