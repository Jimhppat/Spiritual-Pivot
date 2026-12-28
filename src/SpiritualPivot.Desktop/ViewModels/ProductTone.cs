using SpiritualPivot.Kernel.Runs;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>产品格的颜色分类，始终配合状态文字。</summary>
public enum ProductTone
{
    /// <summary>白底，不表示好坏。</summary>
    Plain,

    /// <summary>浅蓝，正在通电。</summary>
    Running,

    /// <summary>浅绿，合格。</summary>
    Passed,

    /// <summary>深红，不良。</summary>
    Failed
}

/// <summary>按产品状态取颜色分类。</summary>
internal static class ProductTones
{
    public static ProductTone Of(RunProductState? state) => state switch
    {
        RunProductState.SelfTesting or RunProductState.Aging => ProductTone.Running,
        RunProductState.SelfTestPassed or RunProductState.Pass => ProductTone.Passed,
        RunProductState.SelfTestFailed or RunProductState.Fail => ProductTone.Failed,
        _ => ProductTone.Plain
    };
}
