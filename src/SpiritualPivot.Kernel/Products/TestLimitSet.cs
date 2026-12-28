using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Kernel.Products;

/// <summary>单个物理量的合格范围，等于边界算合格。</summary>
public sealed record QuantityLimit
{
    public QuantityLimit(double? min, double? max)
    {
        if (min is null && max is null) throw new ArgumentException("上限和下限至少要有一个。", nameof(min));
        if (min is { } low && !double.IsFinite(low)) throw new ArgumentException("下限必须是有限数值。", nameof(min));
        if (max is { } high && !double.IsFinite(high)) throw new ArgumentException("上限必须是有限数值。", nameof(max));
        if (min > max) throw new ArgumentException("下限不能大于上限。", nameof(min));
        (Min, Max) = (min, max);
    }

    public double? Min { get; }
    public double? Max { get; }

    public bool Contains(double value) => double.IsFinite(value) && !(value < Min) && !(value > Max);
}

/// <summary>单次超限的测量证据，不等于判不良。</summary>
public sealed record LimitViolation(
    Quantity Quantity,
    double MeasuredValue,
    double? MinLimit,
    double? MaxLimit,
    Guid ChannelId,
    DateTimeOffset At,
    string? StageName);

/// <summary>一个配方步骤的上下限，只用于对应功能的通道。</summary>
public sealed class TestLimitSet
{
    private readonly KeyValuePair<Quantity, QuantityLimit>[] _ordered;

    private TestLimitSet(ChannelFunction function, Dictionary<Quantity, QuantityLimit> limits)
    {
        Function = function;
        Limits = limits.AsReadOnly();
        _ordered = [.. limits.OrderBy(static pair => pair.Key)];
    }

    public ChannelFunction Function { get; }
    public IReadOnlyDictionary<Quantity, QuantityLimit> Limits { get; }

    /// <summary>读取步骤的上下限，步骤没填参数时为空。</summary>
    public static TestLimitSet FromStep(RecipeParameterPack pack, FlowParameterStep step)
    {
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(step);

        var function = FlowFunctions.Find(step.FunctionCode);
        var channel = function == FlowFunctions.Power ? ChannelFunction.DcSupply
            : function == FlowFunctions.Load ? ChannelFunction.Load
            : throw new ArgumentException($"步骤功能“{step.FunctionCode}”没有测量上下限。", nameof(step));

        var limits = new Dictionary<Quantity, QuantityLimit>();
        if (!pack.StepParams.TryGetValue(step.StepId, out var values)) return new(channel, limits);

        StepParameters.Validate(function, isEnd: false, values,
            (message, _) => throw new ArgumentException($"参数包“{pack.Name}”：{message}", nameof(pack)));
        Add(Quantity.Voltage, StepParameters.VoltageMinKey, StepParameters.VoltageMaxKey);
        Add(Quantity.Current, StepParameters.CurrentMinKey, StepParameters.CurrentMaxKey);
        return new(channel, limits);

        void Add(Quantity quantity, string minKey, string maxKey)
        {
            var (min, max) = (values.GetValueOrDefault(minKey)?.Number, values.GetValueOrDefault(maxKey)?.Number);
            if (min is not null || max is not null) limits.Add(quantity, new(min, max));
        }
    }

    /// <summary>比较一次采样，没有可比的读数时不算测量。</summary>
    public (bool Evaluated, LimitViolation? Violation) Evaluate(ChannelSample sample, string? stageName = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (sample.OutputOn == false) return (false, null);

        var evaluated = false;
        LimitViolation? violation = null;
        foreach (var (quantity, limit) in _ordered)
        {
            if (!sample.Values.TryGetValue(quantity, out var value)) continue;
            // 任一读数无效就整次作废，不采信其他读数。
            if (!double.IsFinite(value)) throw new ArgumentException($"{quantity} 读数不是有限数值。", nameof(sample));
            evaluated = true;
            if (violation is null && !limit.Contains(value))
                violation = new(quantity, value, limit.Min, limit.Max, sample.ChannelId, sample.At, stageName);
        }

        return (evaluated, violation);
    }
}
