using System.ComponentModel;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

internal sealed class RegularTopologyViewModel : INotifyPropertyChanged
{
    private readonly Dictionary<NodeType, string?> _inputs = [];

    public RegularTopologyViewModel(string projectName, TopologyProfile profile)
    {
        ProjectName = projectName;
        SetProfile(profile);
    }

    public string ProjectName { get; }
    public TopologyProfile Profile { get; private set; } = TopologyProfile.Full;
    public IReadOnlyList<Level> Levels { get; private set; } = [];
    public RegularTopologyPlan? Plan { get; private set; }
    public bool CanGenerate => Plan is not null;
    public string Summary { get; private set; } = string.Empty;

    internal void SetProfile(TopologyProfile profile)
    {
        // 切换中间层级后，保留每种节点原来的输入，避免数量跟着行号错位。
        foreach (var level in Levels) _inputs[level.Type] = level.Input;
        Profile = profile;
        var levels = new List<Level>();
        var parent = NodeType.Project;
        foreach (var type in profile.EnabledLevels)
        {
            var parentLabel = parent == NodeType.Cabinet ? "柜" : TopologyNodeViewModel.Label(parent);
            var label = type == NodeType.Cabinet ? "柜体数量" : $"每{parentLabel}{TopologyNodeViewModel.Label(type)}数";
            levels.Add(new Level(type, label, _inputs.GetValueOrDefault(type, "1"), UpdatePreview));
            parent = type;
        }
        Levels = levels;
        UpdatePreview();
        PropertyChanged?.Invoke(this, new(nameof(Levels)));
    }

    private void UpdatePreview()
    {
        var counts = new int[Levels.Count];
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

        var plan = new RegularTopologyPlan(Profile, counts);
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

    internal sealed class Level(NodeType type, string label, string? initialValue, Action updatePreview) : INotifyPropertyChanged
    {
        public NodeType Type => type;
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
        } = initialValue;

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
