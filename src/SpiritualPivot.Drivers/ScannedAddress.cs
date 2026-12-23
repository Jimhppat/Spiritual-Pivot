using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Drivers;

public enum ScanState
{
    /// <summary>没有应答。</summary>
    Silent,

    /// <summary>有数据，但无法解析。</summary>
    Garbled,

    /// <summary>有应答，但没有驱动认识它。</summary>
    Unknown,

    /// <summary>型号无法核实，需要人工确认。</summary>
    Possible,

    /// <summary>型号已核实。</summary>
    Confirmed
}

/// <summary>一个从站号的扫描结果，独占总线时为 null。</summary>
public sealed record ScannedAddress(int? Station, ScanState State, IReadOnlyList<DeviceModel> Models, string Detail, TimeSpan Elapsed);
