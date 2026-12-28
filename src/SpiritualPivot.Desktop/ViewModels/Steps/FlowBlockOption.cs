using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>右侧积木栏中的一个只读内核功能块。</summary>
public sealed class FlowBlockOption(FlowFunction function) : EditNode
{
    public FlowFunction Function { get; } = function;
    public string Code => Function.Code;
    public string Category => Function.Category;
    public string Name => Function.Name;
    public string PairName => Function.PairName ?? "";
    public bool IsPair => Function.IsPair;

    /// <summary>当前插入位置能否添加前一半或单步功能。</summary>
    public bool CanOpen { get; private set; }

    /// <summary>当前插入位置能否添加成对功能的后一半。</summary>
    public bool CanClose { get; private set; }

    internal void SetInsertable(bool canOpen, bool canClose)
    {
        if (CanOpen == canOpen && CanClose == canClose) return;
        (CanOpen, CanClose) = (canOpen, canClose);
        Notify(nameof(CanOpen), nameof(CanClose));
    }
}

/// <summary>右侧积木栏按模块分类的只读分组。</summary>
public sealed record FlowBlockGroup(string Category, IReadOnlyList<FlowBlockOption> Blocks);
