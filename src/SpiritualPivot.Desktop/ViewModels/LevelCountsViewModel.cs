using System.ComponentModel;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>各层级的数量输入、合计与生成说明。</summary>
internal sealed class LevelCountsViewModel(Action changed) : INotifyPropertyChanged
{
    private readonly Dictionary<NodeType, string?> _inputs = [];

    /// <summary>可选的治具层数。</summary>
    public static IReadOnlyList<int> FixtureLevels { get; } = [.. Enumerable.Range(0, TopologyProfile.MaxNestedFixtures + 1)];

    public IReadOnlyList<Level> Levels { get; private set; } = [];
    public string Summary { get; private set; } = string.Empty;

    /// <summary>预填某个层级的数量，显示层级前调用。</summary>
    public void Fill(NodeType type, int count) => _inputs[type] = count.ToString();

    public void Show(NodeType parent, IEnumerable<NodeType> types)
    {
        // 按节点类型保留输入，切换层级不错位。
        foreach (var level in Levels) _inputs[level.Type] = level.Input;
        var levels = new List<Level>();
        foreach (var type in types)
        {
            levels.Add(new Level(type, LabelOf(parent, type), _inputs.GetValueOrDefault(type, "1"), changed));
            parent = type;
        }

        Levels = levels;
        PropertyChanged?.Invoke(this, new(nameof(Levels)));
    }

    /// <summary>按输入算出方案和说明，不能生成时返回空。</summary>
    public RegularTopologyPlan? Preview(Func<int[], RegularTopologyPlan> create, Func<RegularTopologyPlan, string> describe)
    {
        var counts = new int[Levels.Count];
        var invalid = Levels.Where((level, i) => !int.TryParse(level.Input, out counts[i]) ||
                                                 counts[i] is < 1 or > TopologyTree.MaxChildrenPerNode).FirstOrDefault();
        var plan = invalid is null ? create(counts) : null;
        for (var i = 0; i < Levels.Count; i++) Levels[i].Total = plan?.Totals[i].ToString("N0") ?? "—";

        Summary = invalid is not null ? $"“{invalid.Label}”必须是 1 到 {TopologyTree.MaxChildrenPerNode} 之间的整数。"
            : plan!.FitsInMemory ? describe(plan)
            : $"预计新增 {plan.NodeCount:N0} 个节点，超出内存预算，请减少数量。";
        PropertyChanged?.Invoke(this, new(nameof(Summary)));
        return plan?.FitsInMemory == true ? plan : null;
    }

    private static string LabelOf(NodeType parent, NodeType type) => type == NodeType.Cabinet ? "柜体数量"
        : $"每{(parent == NodeType.Cabinet ? "柜" : NodeTypes.LabelOf(parent))}{NodeTypes.LabelOf(type)}数";

    public event PropertyChangedEventHandler? PropertyChanged;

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
