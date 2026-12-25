using SpiritualPivot.Kernel.Auth;

namespace SpiritualPivot.Application.Devices;

/// <summary>点位的功能，名称写入项目文件。</summary>
public enum PointFunction { None, StartStop, FunctionSetting, TemperatureParameter, TemperatureCompensation, Reset }

/// <summary>功能的写法，以及对点位的要求。</summary>
public static class PointFunctions
{
    // 点表不是开关量时，固定用这两个参数。
    private const int OnValue = 1;
    private const int OffValue = 0;

    /// <summary>功能在表格和界面上的写法。</summary>
    public static IReadOnlyList<(PointFunction Function, string Text)> All { get; } =
    [
        (PointFunction.None, "无"), (PointFunction.StartStop, "启停"), (PointFunction.FunctionSetting, "功能设定"),
        (PointFunction.TemperatureParameter, "温度参数"), (PointFunction.TemperatureCompensation, "温度补偿"),
        (PointFunction.Reset, "复位信号")
    ];

    public static string TextOf(PointFunction function) => All.First(item => item.Function == function).Text;

    /// <summary>点位属于哪一类参数，不是参数时为“无”。</summary>
    public static PointFunction ParameterOf(PlcPoint point) => point.Function switch
    {
        PointFunction.FunctionSetting or PointFunction.TemperatureCompensation => point.Function,
        // 绑定了温区的点位不用再选功能。
        _ when point.Function == PointFunction.TemperatureParameter || point.ZoneId is not null => PointFunction.TemperatureParameter,
        _ => PointFunction.None
    };

    /// <summary>下发需要的最低角色，不限制时为空。</summary>
    public static UserRole? RoleFor(PlcPoint point) => ParameterOf(point) switch
    {
        PointFunction.None => null,
        PointFunction.TemperatureParameter => UserRole.Technician,
        _ => UserRole.Engineer
    };

    /// <param name="role">当前账号的角色，未登录时为空。</param>
    public static bool Allows(PlcPoint point, UserRole? role) => RoleFor(point) is not { } needed || role >= needed;

    /// <summary>启停开始时写的选项。</summary>
    public static PointPreset? StartOf(PlcPoint point) => OnOf(point);

    /// <summary>启停停止时写的选项。</summary>
    public static PointPreset? StopOf(PlcPoint point) => OffOf(point);

    /// <summary>复位时写的选项。</summary>
    public static PointPreset? ResetOf(PlcPoint point) => OnOf(point);

    /// <summary>复位后写回的选项，没有时不能复位。</summary>
    public static PointPreset? ReleaseOf(PlcPoint point) => OffOf(point);

    /// <summary>点位不适合所选功能时返回原因。</summary>
    public static string? Misfit(PlcPoint point) => point.Function switch
    {
        not PointFunction.None when !PointControl.Supports(point) =>
            $"功能“{TextOf(point.Function)}”只能用于读写的位或 16 位整数。",
        PointFunction.StartStop when StartOf(point) is null || StopOf(point) is null =>
            "功能“启停”需要开关量，或点表有参数 1（开始）和 0（停止）。",
        PointFunction.Reset when ResetOf(point) is null => "功能“复位信号”需要开关量，或点表有参数 1（复位）。",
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

    /// <summary>开关量按状态取，触发值和名称可以改。</summary>
    private static PointPreset? OnOf(PlcPoint point) =>
        PointPresets.TableOf(point).Switch is { } pair ? pair.On : OptionOf(point, OnValue);

    private static PointPreset? OffOf(PlcPoint point) =>
        PointPresets.TableOf(point).Switch is { } pair ? pair.Off : OptionOf(point, OffValue);

    private static PointPreset? OptionOf(PlcPoint point, int value) =>
        PointControl.OptionsOf(point).FirstOrDefault(option => option.Value == value);
}
