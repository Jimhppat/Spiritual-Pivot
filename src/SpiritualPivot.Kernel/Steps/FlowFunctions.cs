namespace SpiritualPivot.Kernel.Steps;

/// <summary>内核内置流程功能定义，成对功能含前后两个名称。</summary>
public sealed record FlowFunction(string Code, string Name, string? PairName = null, string? ExclusiveWith = null)
{
    public bool IsPair => PairName is not null;

    /// <summary>返回步骤显示名。</summary>
    public string TextOf(bool isEnd) => isEnd ? PairName ?? Name : Name;
}

/// <summary>内核持有的只读内置功能目录。</summary>
public static class FlowFunctions
{
    public static FlowFunction Power { get; } = new("power", "开机", "关机");
    public static FlowFunction DcSupply { get; } = new("dc_supply", "直流供电", "断开供电");
    public static FlowFunction Load { get; } = new("load", "拉载", "卸载");
    public static FlowFunction Charge { get; } = new("charge", "开始充电", "停止充电", ExclusiveWith: "discharge");
    public static FlowFunction Discharge { get; } = new("discharge", "开始放电", "停止放电", ExclusiveWith: "charge");
    public static FlowFunction Reset { get; } = new("reset", "复位");
    public static FlowFunction ZoneTemperature { get; } = new("zone_temperature", "温区设定");

    public static IReadOnlyList<FlowFunction> All { get; } =
        [Power, DcSupply, Load, Charge, Discharge, Reset, ZoneTemperature];

    private static readonly Dictionary<string, FlowFunction> ByCode =
        All.ToDictionary(item => item.Code, StringComparer.Ordinal);

    /// <summary>按内核功能码查找，不存在时返回空。</summary>
    public static FlowFunction? Find(string? code) =>
        code is not null ? ByCode.GetValueOrDefault(code) : null;

    /// <summary>判断在当前已开启集合下能否插入该步骤。</summary>
    public static bool CanInsert(FlowFunction function, bool isEnd, IReadOnlySet<string> openCodes)
    {
        if (!function.IsPair) return !isEnd;
        var isOpen = openCodes.Contains(function.Code);
        if (isEnd) return isOpen;
        return !isOpen && (function.ExclusiveWith is null || !openCodes.Contains(function.ExclusiveWith));
    }
}
