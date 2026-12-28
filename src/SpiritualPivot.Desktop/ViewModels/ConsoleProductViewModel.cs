using System.ComponentModel;
using SpiritualPivot.Application.Runs;
using SpiritualPivot.Kernel.Runs;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制组卡片中的一个产品，显示状态和颜色。</summary>
public sealed class ConsoleProductViewModel : INotifyPropertyChanged
{
    private ProductTone _tone;

    /// <param name="nodeId">产品位标识。</param>
    /// <param name="path">物理路径，悬停时显示。</param>
    /// <param name="barcodeCount">应扫条码数。</param>
    /// <param name="channels">直属这个产品位的通道。</param>
    internal ConsoleProductViewModel(Guid nodeId, string path, int barcodeCount, IReadOnlyList<RunChannel> channels) =>
        (NodeId, Path, BarcodeCount, Channels) = (nodeId, path, barcodeCount, channels);

    public string Path { get; }
    internal Guid NodeId { get; }
    internal int BarcodeCount { get; }
    internal IReadOnlyList<RunChannel> Channels { get; }

    /// <summary>状态文字。</summary>
    public string State { get; private set; } = "";
    public bool IsRunning => _tone == ProductTone.Running;
    public bool IsPassed => _tone == ProductTone.Passed;
    public bool IsFailed => _tone == ProductTone.Failed;

    internal void Show(RunProductState state)
    {
        var (text, tone) = (GroupRunText.Of(state), ProductTones.Of(state));
        if ((State, _tone) == (text, tone)) return;
        (State, _tone) = (text, tone);
        foreach (var name in (string[])[nameof(State), nameof(IsRunning), nameof(IsPassed), nameof(IsFailed)])
            PropertyChanged?.Invoke(this, new(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
