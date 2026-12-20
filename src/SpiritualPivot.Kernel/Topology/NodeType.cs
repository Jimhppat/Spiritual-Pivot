namespace SpiritualPivot.Kernel.Topology;

/// <summary>
/// 拓扑节点类型。显式枚举值直接用于 SQLite 持久化，禁止随意更改已有数值映射。
/// </summary>
public enum NodeType
{
    Project = 1,
    Cabinet = 2,
    Layer = 3,
    Slot = 4,
    Fixture = 5,
    ProductPosition = 6
}
