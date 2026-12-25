using SpiritualPivot.Kernel.Auth;

namespace SpiritualPivot.Application.Devices;

/// <summary>点位的功能，名称写入项目文件。</summary>
public enum PointFunction { None, StartStop, ZoneTemperature, DeviceParameter }

/// <summary>功能的写法，以及对点位的要求。</summary>
public static class PointFunctions
{
    private const int StartValue = 1;
    private const int StopValue = 0;

    /// <summary>功能在表格和界面上的写法。</summary>
    public static IReadOnlyList<(PointFunction Function, string Text)> All { get; } =
    [
        (PointFunction.None, "无"), (PointFunction.StartStop, "启停"), (PointFunction.ZoneTemperature, "温区设定"),
        (PointFunction.DeviceParameter, "设备参数")
    ];

    public static string TextOf(PointFunction function) => All.First(item => item.Function == function).Text;

    /// <summary>设备参数很少修改，工程师及以上才能下发。</summary>
    /// <param name="role">当前账号的角色，未登录时为空。</param>
    public static bool Allows(PlcPoint point, UserRole? role) =>
        point.Function != PointFunction.DeviceParameter || role >= UserRole.Engineer;

    /// <summary>启停开始时写的选项，参数固定为 1。</summary>
    public static PointPreset? StartOf(PlcPoint point) => OptionOf(point, StartValue);

    /// <summary>启停停止时写的选项，参数固定为 0。</summary>
    public static PointPreset? StopOf(PlcPoint point) => OptionOf(point, StopValue);

    /// <summary>点位不适合所选功能时返回原因。</summary>
    public static string? Misfit(PlcPoint point) => point.Function switch
    {
        PointFunction.StartStop when !PointControl.Supports(point) => "功能“启停”只能用于读写的开关量或 16 位整数。",
        PointFunction.StartStop when StartOf(point) is null || StopOf(point) is null =>
            "功能“启停”需要点表有参数 1（开始）和 0（停止）。",
        // 温度直接填数值，不能是开关或选项。
        PointFunction.ZoneTemperature when !PointControl.Supports(point) || !point.HasScale =>
            "功能“温区设定”只能用于读写的 16 位整数，并且不能配置点表。",
        PointFunction.DeviceParameter when !PointControl.Supports(point) => "功能“设备参数”只能用于读写的开关量或 16 位整数。",
        _ => null
    };

    /// <summary>表格没有功能列时，沿用同编号点位的功能。</summary>
    public static IReadOnlyList<PlcPoint> Keep(IReadOnlyList<PlcPoint> next, IReadOnlyList<PlcPoint> current)
    {
        var functions = current.ToDictionary(point => (point.Area, point.Number), point => point.Function);
        return [.. next.Select(point => point with { Function = functions.GetValueOrDefault((point.Area, point.Number)) })
            .Select(point => Misfit(point) is null ? point : point with { Function = PointFunction.None })];
    }

    /// <summary>表格不含温区，沿用同编号点位的绑定。</summary>
    public static IReadOnlyList<PlcPoint> KeepZones(IReadOnlyList<PlcPoint> next, IReadOnlyList<PlcPoint> current)
    {
        var zones = current.ToDictionary(point => (point.Area, point.Number), point => point.ZoneId);
        return [.. next.Select(point => point with { ZoneId = zones.GetValueOrDefault((point.Area, point.Number)) })];
    }

    /// <summary>换成新的点位后，会失去功能或温区的点位数量。</summary>
    public static int CountLost(IReadOnlyList<PlcPoint> next, IReadOnlyList<PlcPoint> current)
    {
        var kept = next.Select(point => (point.Area, point.Number, point.Function, point.ZoneId)).ToHashSet();
        return current.Count(point => (point.Function != PointFunction.None || point.ZoneId is not null) &&
            !kept.Contains((point.Area, point.Number, point.Function, point.ZoneId)));
    }

    private static PointPreset? OptionOf(PlcPoint point, int value) =>
        PointControl.OptionsOf(point).FirstOrDefault(option => option.Value == value);
}
