namespace SpiritualPivot.Application.Devices;

/// <summary>解析好的点表，开关量记住哪项是 OFF 和 ON。</summary>
/// <param name="Switch">不是开关量时为空，与名称无关。</param>
public sealed record PresetTable(IReadOnlyList<PointPreset> Options, (PointPreset Off, PointPreset On)? Switch)
{
    public static PresetTable Empty { get; } = new([], null);

    /// <summary>统一写法，存入项目和表格。</summary>
    public string Text => Switch is not { } pair || PointPresets.IsOff(pair.Off.Name) && PointPresets.IsOn(pair.On.Name)
        ? PointPresets.Format(Options) : $"OFF:{PointPresets.Format([pair.Off])};ON:{PointPresets.Format([pair.On])}";
}
