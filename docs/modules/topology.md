# 物理拓扑、节点分组与逻辑通道设计

| 项 | 内容 |
|---|---|
| 状态 | 已实现物理拓扑、多层治具、分级控制组和温区、逻辑通道、通道映射、点位归属、项目保存及桌面编辑 |
| 日期 | 2026-12-28 |
| 技术栈 | .NET 10 / C# 14 / SQLite + Dapper |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 模块定位与边界

这个模块用来描述老化测试设备的**静态物理结构**、**节点分组（控制组与温区）**以及**挂载在物理节点上的逻辑通道**，并负责整套项目数据的原子落盘与并发防覆盖。

- **管什么**：项目物理拓扑树、按项目启用中间层、同一项目混用不同层数的治具、一键生成规则拓扑、控制组、温区、物理节点上的逻辑通道、通道映射、条码数量默认值配置、编辑草稿与原子保存。
- **不管什么**：扫码运行记录（见 [条码配置与深度优先扫码](scanning.md)）、串口/TCP 总线与模块配置（见 [项目总线、模块与连接管理](connectivity.md)）、硬件通信与实时通道状态（见 [硬件接入、运行层与仿真](device-access.md)）。

```mermaid
flowchart LR
    UI["Desktop (拓扑页 / 逻辑分区页 / 参数设定页 / 通道映射页)"]
    Editor["Application (TopologyEditor / RegularTopologyPlan)"]
    Kernel["Kernel (TopologyTree / TopologyProfile / NodeGroup / ChannelTwin)"]
    Store["Persistence (TopologyProject / SqliteTopologyStore / PhysicalPositionFile)"]

    UI --> Editor
    Editor --> Kernel
    Editor -->|ITopologyProject| Store
    Store --> Kernel
```

---

## 2. 物理拓扑与项目级层级开关

物理节点固定采用 `NodeType` 枚举（数值直接用于 SQLite 持久化，禁止更改已有映射）：

| 枚举值 | 名称 | 是否可关闭 | 说明 |
|---|---|---|---|
| `1` | `Project` | 必选 | 项目根节点，唯一，条码数量恒为 0 |
| `2` | `Cabinet` | 必选 | 柜体 |
| `3` | `Layer` | 可选 | 层（由 `TopologyProfile.EnableLayer` 控制） |
| `4` | `Slot` | 可选 | 槽位（由 `TopologyProfile.EnableSlot` 控制） |
| `5` | `Fixture` | 可选 | 治具（由 `TopologyProfile.EnableFixture` 控制） |
| `6` | `ProductPosition` | 必选 | 产品位（叶子节点） |
| `7`–`10` | `Fixture2`–`Fixture5` | 可选 | 二级到五级治具，见[多层治具](#多层治具) |

三个开关新建项目时确定，之后不能改。治具只有一层时有 8 种路径，项目内所有节点统一遵循：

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

### 多层治具
新建项目时选“治具层数”0 到 5。选 0 时整个项目不用治具；选 1 到 5 时先按这个层数统一生成，之后各处可以改成不同的层数（`TopologyProfile.AllowNestedFixtures`）。

- 最下面的结构层（槽位，没有时是层或柜体）可以放治具，也可以直接放产品位。治具下面放下一级治具或产品位，第五级只能放产品位。
- 同一个上级下面只能放同一种节点，不能既有治具又有产品位。
- **设置治具**：在拓扑页选中槽位只改这一个，选中它的上级就改下面的全部槽位。填层数和每级数量后整体重建，弹窗预填第一个槽位现有的结构。原来的治具和产品位连同通道、映射一起删除，分组成员移出，PLC 点位保留但清除归属，确定前显示数量。保存项目后生效，所以先定好治具再配通道。
- **逐个调整**：节点没有下级时可以选“下级”放什么，已有下级时要先把数量改为 0。
- 条码设置和点位的所属层级只列出用到的治具级别，空项目列出全部。

### 关键规则
- **标识与编号**：所有节点、分组、通道均使用合法 **UUID v7**；同一父节点下子节点物理位置编号 `1..128`，按物理编号排序。
- **一键生成规则拓扑**：`RegularTopologyPlan` 支持为每一级指定 `1..128` 数量，新建项目与空项目重新生成共用 `PopulateEmptyTree`，设置治具用 `ForFixtures` 只生成治具和产品位。
- **级联删除预览**：手动把子节点数量改为 0 或缩减数量时，会级联移除被删节点的全部后代、关联通道和失效的分组成员；桌面端保存前需弹窗预览删除范围并确认。
- **空项目与手动搭树**：可通过 `TopologyProject.CreateEmpty(directory, name, profile)` 创建空项目，再用 `TopologyEditor.SetChildCount` 逐步搭建。

---

## 3. 节点分组与逻辑通道

### 3.1 节点分组（`NodeGroup`）
控制组和温区规则相同，共用一套模型、编辑、存储和页面代码，用 `NodeGroupKind` 区分：

| 用途 | 作用 |
|---|---|
| `Control` 控制组 | 供控制台统一启停、按组扫码，以及直接绑定本组专用的 PLC 接触器点位 |
| `TemperatureZone` 温区 | 划分哪些节点属于同一个温区，并绑定这个温区的 PLC 点位 |

- 两种分组都在侧边栏“逻辑分区”页配置，用胶囊切换。再次进入时保留上次的选择；从控制台窗体进入时直接显示控制组。
- 控制组与温区都可在右侧切换“节点 / 点位”绑定点位，见 [3.2](#32-控制组与温区的点位)。
- 物理层按柜体、层、槽位、治具、产品位组织，实际启用的中间层由项目决定。逻辑层按业务需要建下级，深度和物理层无关。控制组和温区各有一棵树，各自允许多个顶级分区，名称在同一用途内唯一。
- 选中空分区后点“新建下级”。已有成员的分区要再分级时，可先建一个空上级，再选中原分区，指定“上级”并点“移动”。选“顶级”可移回最外层。移动保留分区标识和点位绑定。上级必须存在、用途相同，不能移到自身或下级。删除前需先移走下级。
- 只有末级能勾选物理节点。勾选一个节点包含它的整棵物理子树。同一用途下各末级的范围不能重叠，同一节点可以同时属于一个末级控制组和一个末级温区。上级显示下级的汇总，不能直接改成员。
- `NodeGroup.ParentId` 记录上级，`MemberIds` 只保存直接勾选的节点。`LogicalTree.Resolve(id)` 汇总下级并保留所选分区的标识，供[扫码](scanning.md)和[控制台](device-access.md)按物理顺序展开。移动分区不移动物理节点。
- 拓扑节点被删除时，对应成员自动清理或校验拦截，确保不残留悬空引用。

### 3.2 控制组与温区的点位
- **控制组点位（PLC 接触器分配）**：在“逻辑分区”的控制组中切换到“点位”，列表仅展示[点位表](connectivity.md)中功能为“启停”的 PLC 点位。勾选即可将该接触器直接绑定到当前控制组，并在行内下拉选择接触器类型（`主电源接触器`、`负载输出接触器`、`输入切换接触器`、`辅助接触器`）；首次勾选时自动分配本组尚未使用的第一个接触器类型，同一控制组内每种类型至多绑定 1 个点位。已归属物理节点或温区的点位保持只读保护（需到点位表修改），属于其他控制组的点位会标注所属组名，勾选后可迁移至当前组（若无空闲类型则提示冲突）。
- **温区点位**：在“逻辑分区”的温区中切换到“点位”，勾选[点位表](connectivity.md)中的点位绑定到当前温区。列表含全部 PLC，可以搜索；已属于其他温区的点位显示那个温区的名称，勾选后移过来。
- 一个点位至多属于一个温区，一个温区可以有多个点位，只读点位也能绑定。
- 已归属物理节点或控制组的点位在这里不能勾选，需到[点位表](connectivity.md#点位归属和信号)修改。温区按层级顺序和完整路径显示，参数只列在直接绑定的温区中。
- 侧边栏“参数设定”页用胶囊切换“功能设定”“温度参数”和“温度补偿”，只读取当前显示的一类，点位怎么归类和谁能下发见[参数类点位](connectivity.md#参数类点位)。每个温区占一片区域，从上到下排列，名称在左上角的边框缺口处。区域内按“点位名称：值”显示绑定的点位，一行六个，默认一行高，由点位撑开。
- 页面显示时每秒读取一次，离开就停止。每台 PLC 各读各的，一台出错不影响其他，原因显示在页面上方；没有读到的值留空，不显示旧值。
- 可读写的点位，有权限的账号点击数值就能下发，规则与[点位表的下发](connectivity.md)相同。

### 3.3 逻辑通道（`ChannelTwin`）
- 挂在非根物理节点（柜体至产品位）上的独立逻辑通道，由 `(Id, NodeId, Name, Function)` 组成。
- 名称在同一物理节点下唯一，可改名；`Id` 不随显示顺序或改名变化。
- 桌面端“通道映射”页复用拓扑页的惰性节点树，节点旁的数字是通道数。支持单节点新增/改名/删除通道，以及批量新增：填写每个产品位几个通道，范围内不足的补齐，已有的不动。这个数量只在新增时使用，不保存，也不作为上限。
- 每个通道选一个[功能](functions.md#7-通道的功能)，如“直流供电”“拉载”。新增的通道为“未选功能”，选好后才能映射，选过后只能换成别的功能。
- “选择功能”作用于选中节点范围内的全部通道，同名通道一起选。同名通道的功能不同时显示“不一致”，不选就不改。
- 换功能后，原来的模块做不了新功能的，映射一起解除，确定前显示会解除几个。

### 3.4 通道映射（`ChannelBinding`）
记录通道接在哪个模块的第几路，由 `(ChannelId, DeviceId, Line)` 组成，在“通道映射”页配置。它是静态配置，不读取设备，也不下发。

- 一个通道对一路，一路只能给一个通道。模块和路号只存在映射里，不写进内核的通道，换硬件不用改通道。
- 只列出能做该通道功能的模块，并显示这个模块支持的模式。能做什么和有几路都由驱动决定，PLC 没有路数，不会列出。已被占用的路显示使用它的通道，不能选。
- 批量映射按通道名称分列，每种名称各选起始模块和起始路，同一产品位的通道可以接在不同模块上：
  - 往下排时跳过做不了该功能的模块。共用队伍的几列，只用这些功能都能做的模块。
  - 没有选功能，或没有模块能做的列，只能选“不映射”。
  - 各列按产品位的物理顺序往下取路，一个模块排满接下一个，顺序是总线、从站号。产品位没有该名称的通道时不占路。
  - 选“接在上一个后面”时与上一列共用队伍，同一产品位的通道挨着接，先后按列的顺序。
  - 选“不映射”的列不改动，原有的映射仍然占路。
  - 参与的通道原有的映射会被替换，预览中列出原来的位置。
  - 路数不够、两列排到同一路，或者要用的路被不参与的通道占用时，整批不改。
- 删除通道时映射一起删除。删除模块、总线或缩减拓扑时，相关映射解除，操作前提示。
- 换型号时，如果已映射的路在新型号中不存在，或新型号做不了那一路通道的功能，拒绝更换。
- 缺少驱动时不知道路数和功能，映射照常保留和保存，列表中注明“缺少驱动”。
- 旧项目中没有选功能就映射好的通道，映射照常保留。
- 控制台为控制组选择测试配方时，`GroupHardwareResolver` 按控制组物理子树内的 `ChannelTwin`（`ChannelFunction`）与 `ChannelBinding` 结合驱动能力编译出精确的总线/模块/路号路由并校验全叶覆盖，详见 [device-access.md](device-access.md#控制组配方绑定plc-接触器与源载硬件路由解析)。

---

## 4. 应用层编辑与提交模型

`TopologyEditor` 持有项目签出的工作副本，负责把拓扑、条码默认配置、控制组、温区、逻辑通道、通道映射、总线、模块与点位表纳入同一套“编辑 → 预览 → 一次性提交 / 放弃”事务流程：

```csharp
public interface ITopologyProject
{
    TopologyTree SnapshotTree();
    BarcodeDefaultProfile GetBarcodeDefaults();
    IReadOnlyList<NodeGroup> GetControlGroups();
    IReadOnlyList<NodeGroup> GetTemperatureZones();
    IReadOnlyList<ChannelTwin> GetChannels();
    IReadOnlyList<BusDefinition> GetBuses();
    IReadOnlyList<DeviceDefinition> GetDevices();
    IReadOnlyList<PlcPoint> GetPoints();
    IReadOnlyList<ChannelBinding> GetChannelBindings();

    void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
        IReadOnlyList<NodeGroup> controlGroups, IReadOnlyList<NodeGroup> temperatureZones,
        IReadOnlyList<ChannelTwin> channels,
        IReadOnlyList<BusDefinition> buses, IReadOnlyList<DeviceDefinition> devices,
        IReadOnlyList<PlcPoint> points, IReadOnlyList<ChannelBinding> bindings);
}
```

- 编辑期间不改已落盘数据；`Save()` 时在单个写流程内完成校验与落盘，`Discard()` 丢弃全部未保存修改。
- 任一批量操作（如批量改条码数量、批量删节点）在修改前先完整校验，失败时不产生半成品状态。

---

## 5. 持久化、兼容与并发保护

每个项目由项目目录下的两个核心文件组成：

```text
<项目目录>/
  <项目名>.db                ← 项目 SQLite 库
  <项目名>.positions.json    ← 节点物理编号文件（独立校验防错乱）
```

### 5.1 项目 SQLite 表一览
- `TopologyNodes`：节点表（含 `BarcodeCount`，约束 `0..64` 且根节点为 0）
- `ProjectTopology`：`user_version` 为 `1` 或 `2` 时存在，保存一条与根 UUID 匹配的层级开关配置。`2` 表示允许多层治具，新建时治具层数选 1 以上的项目使用
- `ProjectSettings`：可选表，保存柜体、层、槽位、治具和产品位的默认条码数量
- `NestedFixtureDefaults`：`user_version = 2` 时必须存在，保存二级到五级治具的默认条码数量
- `ControlGroups` / `ControlGroupMembers`：可选表，保存控制组与成员
- `TemperatureZones` / `TemperatureZoneMembers`：可选表，保存温区与成员，结构同控制组；旧项目第一次保存温区时创建
- `ChannelTwins`：可选表，保存物理节点上的逻辑通道。旧表没有 `Function` 列，按“未选功能”读取，第一次修改通道并保存时补上。旧程序修改通道后保存，会清空功能
- `ChannelBindings`：可选表，保存通道映射。旧项目第一次保存映射时创建。旧程序不认识这张表，删除已映射的通道或模块时会保存失败，不会留下无效映射
- `ConnectionBuses` / `ConnectionDevices` / `ConnectionPoints`：可选表，保存总线、模块与 PLC 点位表（详见 [connectivity.md](connectivity.md)）

### 5.2 兼容与安全防线
- 两张分区表的 `ParentId` 分别引用本表。旧表缺列时按平级读取，提交分区变更时才补列。打开旧项目不迁移数据。首次保存新配置前请保留整个项目目录副本，旧程序可能忽略或覆盖新关系，回退时用原副本。
- **旧版兼容**：`user_version = 0` 且无 `ProjectTopology` 表的旧项目按完整六层读取，打开、编辑与保存均不强制升级拓扑格式。当前不提供跨层级组合迁移或格式降级。
- **单层治具项目**：`user_version` 为 `0` 或 `1` 的项目保持每处一层治具，不能改成多层，保存后版本不变。旧程序打开 `user_version = 2` 的项目会提示不支持。
- **旧版点位绑定**：旧项目的 `ChannelPoints` 表把点位挂在通道上，打开时把开始写参数 1、停止写参数 0 的转成点位的“启停”功能，下次保存时删除旧表。其余的无法转换，记一条警告日志，保存后不再保留。
- **结构与损坏校验**：打开、重载与写入前均校验表结构、列数、外键和层级冲突；发现未知版本、缺表、缺列、多余列或非法开关直接中止并给出具体原因。
- **并发与防覆盖**：`ProjectAccessLock` 提供跨进程互斥锁；`TopologyProject` 写入前核对数据库基线与 `.positions.json` 字节摘要（CAS），若其他实例改过文件则拒绝覆盖并要求重载；写失败时回滚数据库并恢复位置文件。

---

## 6. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~TopologyTreeTests|FullyQualifiedName~TopologyProfileTests|FullyQualifiedName~NestedFixtureTests|FullyQualifiedName~FixtureLayoutViewModelTests|FullyQualifiedName~TopologyEditorTests|FullyQualifiedName~TopologyProjectPersistenceTests|FullyQualifiedName~ControlGroupTests|FullyQualifiedName~TemperatureZoneTests|FullyQualifiedName~ZonePointTests|FullyQualifiedName~ChannelTwinTests|FullyQualifiedName~ChannelBindingTests|FullyQualifiedName~ChannelFunctionTests|FullyQualifiedName~PointFunctionTests|FullyQualifiedName~T001"
```
