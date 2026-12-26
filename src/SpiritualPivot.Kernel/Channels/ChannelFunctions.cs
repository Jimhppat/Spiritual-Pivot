namespace SpiritualPivot.Kernel.Channels;

/// <summary>通道的功能，名称写入项目文件。</summary>
public enum ChannelFunction { None, DcSupply, Load, Charge, Discharge }

/// <summary>功能的工作模式，每种只属于一个功能。</summary>
public enum FunctionMode
{
    VoltageSource,
    LoadConstantCurrent, LoadConstantVoltage, LoadConstantPower, LoadConstantResistance, LoadLed,
    ChargeConstantCurrent, ChargeConstantVoltage,
    DischargeConstantCurrent
}

/// <summary>功能和模式的定义，不涉及模块型号。</summary>
public static class ChannelFunctions
{
    /// <summary>可以选择的功能，不含“未选功能”。</summary>
    public static IReadOnlyList<ChannelFunction> All { get; } =
        [ChannelFunction.DcSupply, ChannelFunction.Load, ChannelFunction.Charge, ChannelFunction.Discharge];

    public static string TextOf(ChannelFunction function) => function switch
    {
        ChannelFunction.None => "未选功能",
        ChannelFunction.DcSupply => "直流供电",
        ChannelFunction.Load => "拉载",
        ChannelFunction.Charge => "电池充电",
        ChannelFunction.Discharge => "电池放电",
        _ => throw new ArgumentOutOfRangeException(nameof(function), function, "未知的通道功能。")
    };

    public static string TextOf(FunctionMode mode) => Define(mode).Text;

    /// <summary>模式属于哪个功能。</summary>
    public static ChannelFunction FunctionOf(FunctionMode mode) => Define(mode).Function;

    private static (ChannelFunction Function, string Text) Define(FunctionMode mode) => mode switch
    {
        FunctionMode.VoltageSource => (ChannelFunction.DcSupply, "恒压输出"),
        FunctionMode.LoadConstantCurrent => (ChannelFunction.Load, "恒流"),
        FunctionMode.LoadConstantVoltage => (ChannelFunction.Load, "恒压"),
        FunctionMode.LoadConstantPower => (ChannelFunction.Load, "恒功率"),
        FunctionMode.LoadConstantResistance => (ChannelFunction.Load, "恒阻"),
        FunctionMode.LoadLed => (ChannelFunction.Load, "LED"),
        FunctionMode.ChargeConstantCurrent => (ChannelFunction.Charge, "恒流"),
        FunctionMode.ChargeConstantVoltage => (ChannelFunction.Charge, "先恒流后恒压"),
        FunctionMode.DischargeConstantCurrent => (ChannelFunction.Discharge, "恒流"),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "未知的工作模式。")
    };
}
