namespace SpiritualPivot.Kernel.Steps;

/// <summary>内核内置流程功能定义，按模块分类管理。</summary>
public sealed record FlowFunction(string Code, string Category, string Name, string? PairName = null)
{
    public bool IsPair => PairName is not null;

    /// <summary>返回步骤显示名。</summary>
    public string TextOf(bool isEnd) => isEnd ? PairName ?? Name : Name;
}

/// <summary>内核持有的只读内置功能目录。</summary>
public static class FlowFunctions
{
    public static FlowFunction Power { get; } = new("power", "电源", "上电", "下电");
    public static FlowFunction Load { get; } = new("load", "电子负载", "拉载", "卸载");
    public static FlowFunction Plc { get; } = new("plc", "PLC", "吸合", "断开");
    public static FlowFunction Wait { get; } = new("wait", "流程控制", "延时");
    public static FlowFunction Hold { get; } = new("hold", "流程控制", "保持运行");

    public static IReadOnlyList<FlowFunction> All { get; } = [Power, Load, Plc, Wait, Hold];

    private static readonly Dictionary<string, FlowFunction> ByCode =
        All.ToDictionary(item => item.Code, StringComparer.Ordinal);

    /// <summary>按内核功能码查找，不存在时返回空。</summary>
    public static FlowFunction? Find(string? code) =>
        code is not null ? ByCode.GetValueOrDefault(code) : null;

    /// <summary>判断功能码是否属于延时控制步骤。</summary>
    public static bool IsTiming(string? code) =>
        string.Equals(code, Wait.Code, StringComparison.Ordinal);

    /// <summary>判断功能码是否属于工作驻留锚点步骤。</summary>
    public static bool IsHold(string? code) =>
        string.Equals(code, Hold.Code, StringComparison.Ordinal);

    /// <summary>判断在当前已开启集合下能否插入该步骤。</summary>
    public static bool CanInsert(FlowFunction function, bool isEnd, IReadOnlySet<string> openCodes)
    {
        if (!function.IsPair) return !isEnd;
        var isOpen = openCodes.Contains(function.Code);
        return isEnd ? isOpen : !isOpen;
    }
}
