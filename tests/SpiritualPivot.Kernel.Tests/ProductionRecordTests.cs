using SpiritualPivot.Kernel.Analytics;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using Xunit;
using static SpiritualPivot.Kernel.Tests.ProductionSamples;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>测试标识与产能记录的校验测试。</summary>
public sealed class ProductionRecordTests
{
    [Fact]
    public void RunId_IsNullUntilStart_ThenStable_AndNewForEveryRetest()
    {
        var standby = ProductSlot.Empty(Guid.CreateVersion7()).Load(["SN1"], T0);
        Assert.Null(standby.Product!.RunId);

        var started = standby.StartTest("老化", T0);
        var id = started.Product!.RunId;
        Assert.NotNull(id);
        Assert.Equal(id, started.CompleteTest(T0).Product!.RunId);
        Assert.Equal(id, started.AbortTest("停止", T0).Product!.RunId);
        Assert.Equal(id, started.ReportFault("过温", T0).ClearFault(T0).Product!.RunId);
        Assert.NotEqual(id, standby.StartTest("老化", T0).Product!.RunId);
    }

    [Fact]
    public void Record_KeepsAnIndependentCopy_AndAcceptsEqualTimes()
    {
        string[] barcodes = [" 001 ", "=SN2"];
        var record = new ProductionRecord(Context(), barcodes, ProductState.Pass, T0, T0, endReason: "  ");
        barcodes[0] = "改了";

        Assert.Equal(["001", "=SN2"], record.Barcodes);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)record.Barcodes)[0] = "x");
        Assert.Equal((TimeSpan.Zero, null, null), (record.Duration, record.EndReason, record.FailureDirection));
    }

    [Fact]
    public void Failure_KeepsAllEvidence_AndDerivesDirection_WithSeparateEndReason()
    {
        var evidence = Violation(T0, measured: 11);
        var record = new ProductionRecord(Context(), ["SN"], ProductState.Fail, T0, T0.AddMinutes(1), evidence, "过温");
        Assert.Equal((evidence, FailureDirection.Low, "过温"), (record.Violation, record.FailureDirection, record.EndReason));
        Assert.Equal(FailureDirection.High, Record(ProductState.Fail, T0, measured: 13).FailureDirection);

        var onlyMin = evidence with { MaxLimit = null };
        Assert.Equal(FailureDirection.Low, Fail(onlyMin).FailureDirection);
        Assert.Equal(FailureDirection.High, Fail(evidence with { MinLimit = null, MeasuredValue = 20 }).FailureDirection);

        static ProductionRecord Fail(LimitViolation violation) => new(Context(), ["SN"], ProductState.Fail, T0, T0, violation);
    }

    [Fact]
    public void InvalidEvidence_IsRejected()
    {
        var good = Violation(T0);
        LimitViolation?[] bad =
        [
            null,
            good with { MeasuredValue = 12 },
            good with { MeasuredValue = 12.6 },
            good with { MeasuredValue = double.NaN },
            good with { MinLimit = null, MaxLimit = null },
            good with { MinLimit = 13, MaxLimit = 12 },
            good with { ChannelId = Guid.Empty },
            good with { Quantity = (Quantity)99 },
            good with { At = T0.AddTicks(-1) },
            good with { At = T0.AddTicks(1) }
        ];
        Assert.All(bad, violation => Assert.ThrowsAny<ArgumentException>(
            () => new ProductionRecord(Context(), ["SN"], ProductState.Fail, T0, T0, violation)));
        Assert.Throws<ArgumentException>(() => new ProductionRecord(Context(), ["SN"], ProductState.Pass, T0, T0, good));
        Assert.Throws<ArgumentException>(() => new ProductionRecord(Context(), ["SN"], ProductState.Aborted, T0, T0, good));
    }

    [Fact]
    public void InvalidOutcomeTimeBarcodeOrIdentity_IsRejected()
    {
        foreach (var outcome in new[] { ProductState.Pending, ProductState.Testing, (ProductState)99 })
            Assert.Throws<ArgumentOutOfRangeException>(() => new ProductionRecord(Context(), ["SN"], outcome, T0, T0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProductionRecord(Context(), ["SN"], ProductState.Pass, T0, T0.AddTicks(-1)));
        Assert.Throws<ArgumentException>(() => new ProductionRecord(Context(), [], ProductState.Pass, T0, T0));
        Assert.Throws<ArgumentException>(() => new ProductionRecord(Context(), [" "], ProductState.Pass, T0, T0));

        Assert.Throws<ArgumentException>(() => Context(id: Guid.Empty));
        Assert.Throws<ArgumentException>(() => Context(project: Guid.Empty));
        Assert.Throws<ArgumentException>(() => Context(projectName: " "));
        Assert.Throws<ArgumentException>(() => Context(recipe: ""));
        Assert.Throws<ArgumentException>(() => Context(group: Guid.Empty));
        Assert.Throws<ArgumentException>(() => Context(groupPath: " "));
        Assert.Throws<ArgumentException>(() => new ProductionRunContext(Group, Project, "产线", false, Group, "位1", "老化", controlGroupPath: "A组"));
        Assert.Null(Context(model: " ", groupPath: null).ProductModel);
    }

    [Fact]
    public void DuplicateBarcodes_AreRejected_AndStructuralEqualityComparesBarcodes()
    {
        Assert.Throws<ArgumentException>(() => new ProductionRecord(Context(), ["SN1", " SN1 "], ProductState.Pass, T0, T0));

        var ctx = Context();
        var a = new ProductionRecord(ctx, ["SN1", "SN2"], ProductState.Pass, T0, T0.AddSeconds(5));
        var b = new ProductionRecord(ctx, ["SN1", "SN2"], ProductState.Pass, T0, T0.AddSeconds(5));
        var c = new ProductionRecord(ctx, ["SN2", "SN1"], ProductState.Pass, T0, T0.AddSeconds(5));

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);
    }
}
