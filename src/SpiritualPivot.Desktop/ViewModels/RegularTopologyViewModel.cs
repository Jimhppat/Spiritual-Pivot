using System.ComponentModel;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

internal sealed class RegularTopologyViewModel : INotifyPropertyChanged
{
    public RegularTopologyViewModel(string projectName)
    {
        ProjectName = projectName;
        Levels =
        [
            new("柜体数量", UpdatePreview),
            new("每柜层数", UpdatePreview),
            new("每层槽位数", UpdatePreview),
            new("每槽位治具数", UpdatePreview),
            new("每治具产品位数", UpdatePreview)
        ];
        UpdatePreview();
    }

    public string ProjectName { get; }
    public string Instructions => $"每项填写 1 到 {TopologyTree.MaxChildrenPerNode} 之间的整数。生成后仍可逐个调整。";
    public IReadOnlyList<Level> Levels { get; }
    public RegularTopologyPlan? Plan { get; private set; }
    public bool CanGenerate => Plan is not null;
    public string Summary { get; private set; } = string.Empty;

    private void UpdatePreview()
    {
        Span<int> counts = stackalloc int[Levels.Count];
        Plan = null;
        for (var i = 0; i < Levels.Count; i++)
        {
            if (!int.TryParse(Levels[i].Input, out counts[i]) ||
                counts[i] is < 1 or > TopologyTree.MaxChildrenPerNode)
            {
                foreach (var level in Levels) level.Total = "—";
                Summary = $"“{Levels[i].Label}”必须是 1 到 {TopologyTree.MaxChildrenPerNode} 之间的整数。";
                NotifyPreview();
                return;
            }
        }

        var plan = new RegularTopologyPlan(counts[0], counts[1], counts[2], counts[3], counts[4]);
        for (var i = 0; i < Levels.Count; i++)
            Levels[i].Total = plan.Totals[i].ToString("N0");

        Plan = plan.FitsInMemory ? plan : null;
        Summary = CanGenerate
            ? $"将新增 {plan.NodeCount:N0} 个节点，含 {plan.Totals[^1]:N0} 个产品位。"
            : $"预计新增 {plan.NodeCount:N0} 个节点，超出内存预算，请减少数量。";
        NotifyPreview();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void NotifyPreview()
    {
        PropertyChanged?.Invoke(this, new(nameof(Summary)));
        PropertyChanged?.Invoke(this, new(nameof(CanGenerate)));
    }

    internal sealed class Level(string label, Action updatePreview) : INotifyPropertyChanged
    {
        public string Label => label;
        public string? Input
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                updatePreview();
            }
        } = "1";

        public string Total
        {
            get;
            set
            {
                field = value;
                PropertyChanged?.Invoke(this, new(nameof(Total)));
            }
        } = string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
