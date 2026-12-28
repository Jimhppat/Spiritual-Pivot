using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>按各级数量计算总量并生成节点，预览时不分配节点。</summary>
public sealed class RegularTopologyPlan
{
    public RegularTopologyPlan(int cabinets, int layersPerCabinet, int slotsPerLayer,
        int fixturesPerSlot, int positionsPerFixture)
        : this(TopologyProfile.Full, [cabinets, layersPerCabinet, slotsPerLayer, fixturesPerSlot, positionsPerFixture])
    {
    }

    /// <param name="fixtureLevels">治具层数，不填时启用治具的取 1 层。</param>
    public RegularTopologyPlan(TopologyProfile profile, IReadOnlyList<int> countsPerParent, int? fixtureLevels = null)
        : this(profile, PathOf(profile, fixtureLevels), countsPerParent, roots: 1)
    {
    }

    private RegularTopologyPlan(TopologyProfile profile, IReadOnlyList<NodeType> levels, IReadOnlyList<int> countsPerParent, int roots)
    {
        ArgumentNullException.ThrowIfNull(countsPerParent);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(roots);
        Profile = profile;
        Levels = levels;
        if (countsPerParent.Count != Levels.Count)
            throw new ArgumentException("生成数量必须与项目启用的层级一一对应。", nameof(countsPerParent));

        var counts = countsPerParent.ToArray();
        var totals = new long[counts.Length];
        long parents = roots;
        for (var i = 0; i < counts.Length; i++)
        {
            if (counts[i] is < 1 or > TopologyTree.MaxChildrenPerNode)
                throw new ArgumentOutOfRangeException(nameof(countsPerParent), counts[i],
                    $"每级数量必须为 1 到 {TopologyTree.MaxChildrenPerNode} 之间的整数。");

            // 九级都填满会超出 long，到上限为止。
            parents = Cap((Int128)parents * counts[i]);
            totals[i] = parents;
            NodeCount = Cap((Int128)NodeCount + parents);
        }
        Counts = Array.AsReadOnly(counts);
        Totals = Array.AsReadOnly(totals);
    }

    public TopologyProfile Profile { get; }
    public IReadOnlyList<NodeType> Levels { get; }
    public IReadOnlyList<int> Counts { get; }
    public IReadOnlyList<long> Totals { get; }
    public long NodeCount { get; }

    // 按每物理节点约 4 KiB 估算保存峰值内存。
    public bool FitsInMemory => NodeCount < int.MaxValue &&
        NodeCount * 4096 <= GC.GetGCMemoryInfo().TotalAvailableMemoryBytes - GC.GetTotalMemory(false);

    /// <summary>只含治具和产品位，用于重建若干个上级节点。</summary>
    /// <param name="holders">一起重建的上级节点数。</param>
    public static RegularTopologyPlan ForFixtures(
        TopologyProfile profile, int fixtureLevels, IReadOnlyList<int> countsPerParent, int holders)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new(profile, profile.FixturePath(fixtureLevels), countsPerParent, holders);
    }

    /// <summary>在空拓扑树上按计划批量生成节点。</summary>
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
            Populate(tree, tree.Root.Id, defaults, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            // 取消时仅撤回本次新增节点，保留既有配置。
            foreach (var cabinet in tree.GetChildren(tree.Root.Id))
                tree.RemoveNode(cabinet.Id);
            throw;
        }
    }

    /// <summary>在没有下级的节点下面逐级生成。</summary>
    internal void Populate(TopologyTree tree, Guid parentId, BarcodeDefaultProfile defaults,
        CancellationToken cancellationToken = default, int level = 0)
    {
        var type = Levels[level];
        var label = NodeTypes.LabelOf(type);
        var barcodeCount = defaults.Get(type);
        for (var i = 1; i <= Counts[level]; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var child = tree.AddNode(parentId, type, $"{label}{i:D2}", barcodeCount);
            if (level + 1 < Levels.Count) Populate(tree, child.Id, defaults, cancellationToken, level + 1);
        }
    }

    private static IReadOnlyList<NodeType> PathOf(TopologyProfile profile, int? fixtureLevels)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.PathWith(fixtureLevels ?? Math.Min(profile.MaxFixtureLevels, 1));
    }

    private static long Cap(Int128 value) => (long)Int128.Min(value, long.MaxValue);
}
