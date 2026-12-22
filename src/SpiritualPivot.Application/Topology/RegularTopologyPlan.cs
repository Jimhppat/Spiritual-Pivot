using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>按项目启用的物理层级计算每级总量，预览时不分配节点。</summary>
public sealed class RegularTopologyPlan
{
    public RegularTopologyPlan(int cabinets, int layersPerCabinet, int slotsPerLayer,
        int fixturesPerSlot, int positionsPerFixture)
        : this(TopologyProfile.Full, [cabinets, layersPerCabinet, slotsPerLayer, fixturesPerSlot, positionsPerFixture])
    {
    }

    public RegularTopologyPlan(TopologyProfile profile, IReadOnlyList<int> countsPerParent)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(countsPerParent);
        Profile = profile;
        Levels = Array.AsReadOnly(profile.EnabledLevels.ToArray());
        if (countsPerParent.Count != Levels.Count)
            throw new ArgumentException("生成数量必须与项目启用的层级一一对应。", nameof(countsPerParent));

        var counts = countsPerParent.ToArray();
        var totals = new long[counts.Length];
        long parents = 1;
        for (var i = 0; i < counts.Length; i++)
        {
            if (counts[i] is < 1 or > TopologyTree.MaxChildrenPerNode)
                throw new ArgumentOutOfRangeException(nameof(countsPerParent), counts[i],
                    $"每级数量必须为 1 到 {TopologyTree.MaxChildrenPerNode} 之间的整数。");

            parents *= counts[i];
            totals[i] = parents;
            NodeCount += parents;
        }
        Counts = Array.AsReadOnly(counts);
        Totals = Array.AsReadOnly(totals);
    }

    public TopologyProfile Profile { get; }
    public IReadOnlyList<NodeType> Levels { get; }
    public IReadOnlyList<int> Counts { get; }
    public IReadOnlyList<long> Totals { get; }
    public long NodeCount { get; }

    // 保存时会同时持有编辑树、持久化快照及物理编号映射，按每个物理节点 4 KiB 估算峰值。
    public bool FitsInMemory => NodeCount < int.MaxValue &&
        NodeCount * 4096 <= GC.GetGCMemoryInfo().TotalAvailableMemoryBytes - GC.GetTotalMemory(false);

    /// <summary>新建项目和空项目一键拓扑共用此入口，保留原始根节点和签出快照。</summary>
    public void PopulateEmptyTree(TopologyTree tree, BarcodeDefaultProfile defaults,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(defaults);
        if (tree.Profile != Profile)
            throw new InvalidOperationException("生成方案与项目启用的层级不一致。");
        if (tree.NodeCount != 1)
            throw new InvalidOperationException("只能在空项目中生成拓扑。");
        if (!FitsInMemory)
            throw new InvalidOperationException("预计节点数超出当前可用内存，请减少数量。");
        defaults.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            Populate(tree.Root.Id, 0);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            // 开始时只有根节点，撤回本次生成即可保留此前的条码设置和控制组编辑。
            foreach (var cabinet in tree.GetChildren(tree.Root.Id))
                tree.RemoveNode(cabinet.Id);
            throw;
        }

        void Populate(Guid parentId, int level)
        {
            var type = Levels[level];
            var prefix = GetDefaultNamePrefix(type);
            var barcodeCount = defaults.Get(type);
            for (var i = 1; i <= Counts[level]; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var child = tree.AddNode(parentId, type, $"{prefix}{i:D2}", barcodeCount);
                if (level + 1 < Levels.Count) Populate(child.Id, level + 1);
            }
        }
    }

    internal static string GetDefaultNamePrefix(NodeType type) => type switch
    {
        NodeType.Cabinet => "柜体",
        NodeType.Layer => "层",
        NodeType.Slot => "槽位",
        NodeType.Fixture => "治具",
        NodeType.ProductPosition => "产品位",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, $"不支持为节点类型 {type} 生成默认名称。")
    };
}
