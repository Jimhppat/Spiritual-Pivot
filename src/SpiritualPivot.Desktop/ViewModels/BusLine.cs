using SpiritualPivot.Application.Connections;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>总线状况的颜色分级。</summary>
public enum BusGrade { Neutral, Idle, Good, Fair, Slow, Bad }

/// <summary>悬停列表中的一条总线。</summary>
public sealed record BusLine(string Name, string Value, BusGrade Grade)
{
    public static BusLine From(BusStatus bus)
    {
        if (bus is not { Link: BusLink.Online, Latency: { Slowest: { } slowest } latency })
            return new(bus.Name, bus.Link == BusLink.Online ? "--" : Describe(bus.Link), GradeOf(bus.Link));

        // 按显示的整数分级，避免数字与颜色对不上。
        var ms = Math.Max(1, (int)Math.Round(slowest.TotalMilliseconds));
        var missing = latency.Total - latency.Responded;
        return missing == 0 ? new(bus.Name, $"{ms} ms", GradeOf(ms))
            : new(bus.Name, $"{ms} ms（{missing} 台无应答）", BusGrade.Bad);
    }

    public static string Describe(BusLink link) => link switch
    {
        BusLink.NotConnected => "未连接",
        BusLink.Connecting => "连接中",
        BusLink.Measuring => "测量中",
        BusLink.Online => "已连接",
        BusLink.TimedOut => "超时",
        BusLink.Lost => "断线",
        BusLink.Occupied => "占用",
        _ => "断开中"
    };

    public static BusGrade GradeOf(int milliseconds) => milliseconds switch
    {
        <= 100 => BusGrade.Good,
        <= 300 => BusGrade.Fair,
        <= 500 => BusGrade.Slow,
        _ => BusGrade.Bad
    };

    private static BusGrade GradeOf(BusLink link) => link switch
    {
        BusLink.NotConnected => BusGrade.Idle,
        BusLink.TimedOut or BusLink.Lost => BusGrade.Bad,
        BusLink.Occupied => BusGrade.Slow,
        _ => BusGrade.Neutral
    };
}
