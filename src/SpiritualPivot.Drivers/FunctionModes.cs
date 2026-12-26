using DeviceLibrary;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Drivers;

/// <summary>按模块类型换算能做的模式，不区分型号。</summary>
internal static class FunctionModes
{
    public static IReadOnlyList<FunctionMode> Of(DeviceProfile profile) => profile switch
    {
        PowerSupplyProfile => [FunctionMode.VoltageSource],
        LoadProfile load => [.. LoadPairs.Where(pair => load.Modes.HasFlag(pair.Load)).Select(pair => pair.Mode)],
        BidirectionalProfile both => [.. both.Modes.Keys.Select(Of).Distinct().Order()],
        _ => []
    };

    private static readonly (LoadModes Load, FunctionMode Mode)[] LoadPairs =
    [
        (LoadModes.ConstantCurrent, FunctionMode.LoadConstantCurrent), (LoadModes.ConstantVoltage, FunctionMode.LoadConstantVoltage),
        (LoadModes.ConstantPower, FunctionMode.LoadConstantPower), (LoadModes.ConstantResistance, FunctionMode.LoadConstantResistance)
    ];

    private static FunctionMode Of(WorkMode mode) => mode switch
    {
        // 快慢只是上升速度不同。
        WorkMode.ConstantCurrentSlow or WorkMode.ConstantCurrentFast => FunctionMode.LoadConstantCurrent,
        WorkMode.ConstantVoltage => FunctionMode.LoadConstantVoltage,
        WorkMode.ConstantPower => FunctionMode.LoadConstantPower,
        WorkMode.ConstantResistance => FunctionMode.LoadConstantResistance,
        WorkMode.Led => FunctionMode.LoadLed,
        WorkMode.Supply => FunctionMode.VoltageSource,
        WorkMode.BatteryDischarge => FunctionMode.DischargeConstantCurrent,
        WorkMode.BatteryChargeConstantCurrent => FunctionMode.ChargeConstantCurrent,
        WorkMode.BatteryChargeConstantVoltage => FunctionMode.ChargeConstantVoltage,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "未知的双向源载模式。")
    };
}
