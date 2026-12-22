# 项目级可选拓扑

新建项目时，层、槽位、治具默认全部启用。三个开关独立生效，整个项目共用一份配置。创建后可以调整每个父节点的子节点数量，但不能更改层级。清空项目再生成也沿用原配置。

## 结构和数量

创建顺序固定为项目 → 柜体 → 层 → 槽位 → 治具 → 产品位。跳过关闭的类型后，相邻两项构成唯一合法的直接父子关系。项目和产品位分别是根节点和叶节点，柜体始终是项目的直接下级。编辑期间允许空分支。

| 层 | 槽位 | 治具 | 柜体以下的实际路径 |
|---|---|---|---|
| 关 | 关 | 关 | 产品位 |
| 关 | 关 | 开 | 治具 → 产品位 |
| 关 | 开 | 关 | 槽位 → 产品位 |
| 关 | 开 | 开 | 槽位 → 治具 → 产品位 |
| 开 | 关 | 关 | 层 → 产品位 |
| 开 | 关 | 开 | 层 → 治具 → 产品位 |
| 开 | 开 | 关 | 层 → 槽位 → 产品位 |
| 开 | 开 | 开 | 层 → 槽位 → 治具 → 产品位 |

一键生成时每级数量为 1 至 128，按实际父节点计算。本级合计为上一级合计乘以每个父节点的子节点数。预览的物理节点总数不含项目根节点。三个开关全关时，每柜最多直接挂载 128 个产品位。

手动把子节点数量改成 0 将级联移除该父节点的全部后代，需确认删除范围。把条码数量改成 0 仅跳过该节点的扫码，仍会遍历它的子树。

## 实现入口

[TopologyProfile](../../src/SpiritualPivot.Kernel/Topology/TopologyProfile.cs) 定义物理顺序和可选类型。[TopologyTree](../../src/SpiritualPivot.Kernel/Topology/TopologyTree.cs) 在新增、克隆、恢复和校验时使用同一份配置。调用方通过 `tree.Profile.GetAllowedChildType(parent.Type)` 查询下级。保留的静态方法只描述完整层级。

[RegularTopologyPlan](../../src/SpiritualPivot.Application/Topology/RegularTopologyPlan.cs) 的 `Levels`、`Counts`、`Totals` 一一对应。新建和空项目生成共用 `PopulateEmptyTree`。生成前检查配置是否相同，取消时只撤回本次新增节点。保留原有五参数构造方法供完整层级使用。

下例创建 2 个柜体，每柜 8 个槽位，每槽 16 个产品位，共 256 个产品位和 274 个物理节点。

```csharp
var profile = new TopologyProfile(EnableLayer: false, EnableSlot: true, EnableFixture: false);
var plan = new RegularTopologyPlan(profile, [2, 8, 16]);
var project = TopologyProject.Create(directory, "老化测试", plan);
```

如需从空项目逐步搭建，使用 `TopologyProject.CreateEmpty(directory, name, profile)`，然后通过 `TopologyEditor.SetChildCount` 编辑并调用 `Save`。

## 文件兼容与恢复

- 旧项目的 SQLite `user_version` 为 0 且没有 `ProjectTopology` 表，按完整层级读取。打开、编辑和保存均不升级拓扑格式。
- 新项目使用 `user_version = 1`。`ProjectTopology` 只保留一条与根 UUID 匹配的记录，三个开关只接受整数 0 和 1。根外键延迟到事务提交时校验，整树重写期间配置保留。
- 打开、重载和写入前均校验配置与节点关系。未知版本、缺表、缺行、重复记录、非法开关或层级冲突会中止操作。其他实例更改配置后，原实例拒绝覆盖。
- `NodeType` 数值、节点 UUID、物理编号文件和扫描会话格式保持原约定。使用新版程序管理新格式项目。回退程序时保留新项目数据库、配套的 `.positions.json` 及会话目录，旧版继续使用原有旧项目。当前不提供层级迁移或格式降级。

## 监控和扫码

[MonitorProjection](../../src/SpiritualPivot.Application/Monitoring/MonitorProjection.cs) 按物理编号深度优先遍历并提取产品位。有层时保留各真实层，包括空层。无层时用柜体自身标识生成一个显示分区，隐藏层号并释放其列宽，不新增物理节点。

条码设置只列出启用类型，默认值按节点类型读写。控制组覆盖真实子树。普通扫码和分组扫码均保留实际父链和物理顺序。会话创建时冻结路径及应扫数量，历史会话按原快照恢复。

## 验收

执行 `dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj`。组合测试见 [TopologyProfileTests](../../tests/SpiritualPivot.Kernel.Tests/TopologyProfileTests.cs)，旧库兼容和损坏检查见 [TopologyProjectPersistenceTests](../../tests/SpiritualPivot.Kernel.Tests/TopologyProjectPersistenceTests.cs)。

桌面端依次切换八种组合，核对数量输入、真实父级名称和预览总数。创建后检查手动增减、条码筛选、柜体切换、选中产品、保存重开及空项目重新生成。可用旧项目副本核对保存前后的节点标识、物理编号和历史会话。
