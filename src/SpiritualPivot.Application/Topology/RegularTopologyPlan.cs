using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Topology;

/// <summary>从柜体到产品位的五级规则。预览只计算数量，不创建节点。</summary>
public sealed class RegularTopologyPlan
{
    public RegularTopologyPlan(int cabinets, int layersPerCabinet, int slotsPerLayer,
        int fixturesPerSlot, int positionsPerFixture)
    {
        int[] counts = [cabinets, layersPerCabinet, slotsPerLayer, fixturesPerSlot, positionsPerFixture];
        var totals = new long[counts.Length];
        long parents = 1;
        for (var i = 0; i < counts.Length; i++)
        {
            if (counts[i] is < 1 or > TopologyTree.MaxChildrenPerNode)
                throw new ArgumentOutOfRangeException(nameof(counts), counts[i],
                    $"每级数量必须为 1 到 {TopologyTree.MaxChildrenPerNode} 之间的整数。");

            parents *= counts[i];
            totals[i] = parents;
            NodeCount += parents;
        }
        Counts = Array.AsReadOnly(counts);
        Totals = Array.AsReadOnly(totals);
    }

    public IReadOnlyList<int> Counts { get; }
    public IReadOnlyList<long> Totals { get; }
    public long NodeCount { get; }

    // 保存时会同时持有编辑树、持久化快照及物理编号映射，按每个物理节点 4 KiB 估算峰值。
    public bool FitsInMemory => NodeCount < int.MaxValue &&
        NodeCount * 4096 <= GC.GetGCMemoryInfo().TotalAvailableMemoryBytes - GC.GetTotalMemory(false);
}
