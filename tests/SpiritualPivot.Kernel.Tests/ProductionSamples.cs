using SpiritualPivot.Kernel.Analytics;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>产能测试共用的记录样本。</summary>
internal static class ProductionSamples
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
    public static readonly Guid Project = Guid.CreateVersion7();
    public static readonly Guid Group = Guid.CreateVersion7();

    public static ProductionRunContext Context(
        Guid? id = null, Guid? project = null, string projectName = "产线", bool simulated = false, string position = "柜1 / 层1 / 位1",
        string recipe = "老化", string? model = "型号X", Guid? group = null, string? groupPath = "A组") =>
        new(id ?? Guid.CreateVersion7(), project ?? Project, projectName, simulated, Guid.CreateVersion7(), position, recipe, model,
            groupPath is null ? null : group ?? Group, groupPath);

    public static ProductionRecord Record(
        ProductState outcome, DateTimeOffset end, ProductionRunContext? context = null, int minutes = 10, string[]? barcodes = null,
        Quantity quantity = Quantity.Voltage, double measured = 13, string? endReason = null) =>
        new(context ?? Context(), barcodes ?? ["SN1"], outcome, end.AddMinutes(-minutes), end,
            outcome == ProductState.Fail ? Violation(end.AddMinutes(-1), quantity, measured) : null, endReason);

    public static LimitViolation Violation(DateTimeOffset at, Quantity quantity = Quantity.Voltage, double measured = 13) =>
        new(quantity, measured, 11.4, 12.6, Guid.CreateVersion7(), at, "满载");
}
