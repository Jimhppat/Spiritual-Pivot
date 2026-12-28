using System.Globalization;
using SpiritualPivot.Kernel.Analytics;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;

namespace SpiritualPivot.Application.Analytics;

/// <summary>页面和导出共用的产能文字。</summary>
public static class ProductionText
{
    public const string Undefined = "—";
    public const string Unassigned = "未分组";
    public const string TimeFormat = "yyyy-MM-dd HH:mm:ss";

    public static string ModeOf(bool isSimulated) => isSimulated ? "仿真" : "实机";

    public static string OutcomeOf(ProductState outcome) => outcome switch
    {
        ProductState.Pass => "合格",
        ProductState.Fail => "不良",
        ProductState.Aborted => "中止",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "不是已结束的测试结论。")
    };

    public static string QuantityOf(Quantity quantity) => quantity switch
    {
        Quantity.Voltage => "电压",
        Quantity.Current => "电流",
        Quantity.Temperature => "温度",
        _ => throw new ArgumentOutOfRangeException(nameof(quantity), quantity, "未知的物理量。")
    };

    public static string UnitOf(Quantity quantity) => quantity switch
    {
        Quantity.Voltage => "V",
        Quantity.Current => "A",
        Quantity.Temperature => "℃",
        _ => throw new ArgumentOutOfRangeException(nameof(quantity), quantity, "未知的物理量。")
    };

    public static string FailureOf(Quantity quantity, FailureDirection direction) =>
        QuantityOf(quantity) + direction switch
        {
            FailureDirection.High => "过高",
            FailureDirection.Low => "过低",
            _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "未知的超限方向。")
        };

    public static string RecipeOf(ProductionRecipe recipe) =>
        recipe.ProductModel is { } model ? $"{recipe.RecipeName} · {model}" : recipe.RecipeName;

    /// <summary>控制组名称，跨项目查看时带上项目名。</summary>
    public static string GroupOf(ProductionGroup group, bool withProject)
    {
        var path = group.GroupPath ?? Unassigned;
        return withProject ? $"{group.ProjectName} · {path}" : path;
    }

    public static string YieldOf(double? yield) =>
        yield is { } value ? value.ToString("0.00%", CultureInfo.InvariantCulture) : Undefined;

    /// <summary>时长写成时:分:秒，超过一天继续累加小时。</summary>
    public static string DurationOf(TimeSpan? duration)
    {
        if (duration is not { } value) return Undefined;
        if (value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration), value, "测试时长不能为负。");
        return string.Create(CultureInfo.InvariantCulture, $"{(long)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}");
    }

    /// <summary>时段名称，当天有重复小时时标出时差。</summary>
    public static string BucketOf(ProductionSummary summary, ProductionBucket bucket)
    {
        if (summary.Granularity == ProductionGranularity.Day) return bucket.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var repeated = summary.Buckets.Any(other => other != bucket && other.Start.DateTime == bucket.Start.DateTime);
        return bucket.Start.ToString(repeated ? "HH:mm zzz" : "HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>不良时的读数、范围与阶段。</summary>
    public static string EvidenceOf(ProductionRecord record)
    {
        if (record.Violation is not { } violation) return "";
        var unit = UnitOf(violation.Quantity);
        var range = (violation.MinLimit, violation.MaxLimit) switch
        {
            ({ } min, { } max) => $"范围 {Number(min)}–{Number(max)} {unit}",
            ({ } min, null) => $"下限 {Number(min)} {unit}",
            (_, var max) => $"上限 {Number(max!.Value)} {unit}"
        };
        var text = $"{FailureOf(violation.Quantity, record.FailureDirection!.Value)} {Number(violation.MeasuredValue)} {unit}，{range}";
        return violation.StageName is { Length: > 0 } stage ? $"{text}，{stage}" : text;
    }

    private static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
