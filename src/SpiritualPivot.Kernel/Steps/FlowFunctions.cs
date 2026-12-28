namespace SpiritualPivot.Kernel.Steps;

/// <summary>PLC 接触器类型定义。</summary>
public sealed record PlcContactorType(string Code, string Label);

/// <summary>内核内置 PLC 接触器类型目录。</summary>
public static class PlcContactorTypes
{
    public static PlcContactorType MainPower { get; } = new("main_power", "主电源接触器");
    public static PlcContactorType LoadOutput { get; } = new("load_output", "负载输出接触器");
    public static PlcContactorType InputSwitch { get; } = new("input_switch", "输入切换接触器");
    public static PlcContactorType Auxiliary { get; } = new("auxiliary", "辅助接触器");

    public static PlcContactorType Default => MainPower;
    public static IReadOnlyList<PlcContactorType> All { get; } = [MainPower, LoadOutput, InputSwitch, Auxiliary];

    private static readonly Dictionary<string, PlcContactorType> ByCode =
        All.ToDictionary(item => item.Code, StringComparer.Ordinal);

    /// <summary>按类型码查找，不存在返回空。</summary>
    public static PlcContactorType? Find(string? code) =>
        code is not null ? ByCode.GetValueOrDefault(code) : null;

    /// <summary>为空时回退默认类型，非法码返回空。</summary>
    public static PlcContactorType? Resolve(string? code) =>
        code is null ? Default : Find(code);
}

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

    /// <summary>判断功能码是否属于 PLC 接触器步骤。</summary>
    public static bool IsPlc(string? code) =>
        string.Equals(code, Plc.Code, StringComparison.Ordinal);

    /// <summary>返回成对开闭与泳道共用的唯一配对键。</summary>
    public static string PairKey(string functionCode, string? contactorCode = null) =>
        IsPlc(functionCode)
            ? $"{Plc.Code}:{contactorCode ?? PlcContactorTypes.Default.Code}"
            : functionCode;

    /// <summary>解析配对键对应的功能及可选接触器类型。</summary>
    public static bool TryParsePairKey(string? key, out FlowFunction function, out PlcContactorType? contactor)
    {
        if (string.IsNullOrEmpty(key)) { function = null!; contactor = null; return false; }
        if (key.StartsWith($"{Plc.Code}:", StringComparison.Ordinal))
        {
            function = Plc;
            contactor = PlcContactorTypes.Find(key[(Plc.Code.Length + 1)..]);
            return contactor is not null;
        }
        contactor = null;
        if (Find(key) is { IsPair: true } found && !IsPlc(found.Code)) { function = found; return true; }
        function = null!;
        return false;
    }

    /// <summary>格式化步骤可读文本，PLC 附带接触器类型。</summary>
    public static string DescribeStep(string functionCode, bool isEnd, string? contactorCode = null)
    {
        if (Find(functionCode) is not { } fn) return functionCode;
        if (!IsPlc(functionCode)) return fn.TextOf(isEnd);
        var label = contactorCode is null ? PlcContactorTypes.Default.Label
            : PlcContactorTypes.Find(contactorCode)?.Label ?? contactorCode.Trim();
        return label.Length > 0 ? $"{fn.TextOf(isEnd)} · {label}" : fn.TextOf(isEnd);
    }

    /// <summary>判断在当前已开启集合下能否插入该步骤。</summary>
    public static bool CanInsert(FlowFunction function, bool isEnd, IReadOnlySet<string> openKeys)
    {
        if (!function.IsPair) return !isEnd;
        if (IsPlc(function.Code))
        {
            return isEnd
                ? PlcContactorTypes.All.Any(ct => openKeys.Contains(PairKey(Plc.Code, ct.Code)))
                : PlcContactorTypes.All.Any(ct => !openKeys.Contains(PairKey(Plc.Code, ct.Code)));
        }
        var isOpen = openKeys.Contains(function.Code);
        return isEnd ? isOpen : !isOpen;
    }
}
