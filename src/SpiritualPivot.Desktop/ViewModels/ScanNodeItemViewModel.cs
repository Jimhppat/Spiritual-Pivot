using System.ComponentModel;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>条码扫描列表中的单节点视图项。</summary>
public sealed class ScanNodeItemViewModel(NodeScanContext node) : INotifyPropertyChanged
{
    public Guid NodeId => node.NodeId;
    public string Path => node.Path;
    public string TypeName => NodeTypes.LabelOf(node.Type);
    public string ProgressText => $"{node.ScannedCount} / {node.ExpectedCount}";
    public string ScannedBarcodesText => string.Join("　　", node.Barcodes.OfType<string>());

    public string StatusText => node.Status switch
    {
        NodeScanStatus.Complete => "已完成",
        NodeScanStatus.Partial => "进行中",
        _ => "未扫描"
    };

    public IReadOnlyList<string> Slots =>
        node.Barcodes.Select(static (value, index) => $"{index + 1:D2}　{value ?? "—"}").ToArray();

    public bool IsCurrent
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(IsCurrent)));
        }
    }

    internal void Refresh()
    {
        foreach (var name in (string[])[nameof(ProgressText), nameof(ScannedBarcodesText), nameof(StatusText), nameof(Slots)])
            PropertyChanged?.Invoke(this, new(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
