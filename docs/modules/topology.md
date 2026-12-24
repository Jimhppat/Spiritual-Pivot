# 物理拓扑、控制组与逻辑通道设计

| 项 | 内容 |
|---|---|
| 状态 | 核心模型、编辑会话、SQLite/JSON 持久化、拓扑/节点绑定/控制分组桌面页均已实现 |
| 日期 | 2026-12-22 |
| 技术栈 | .NET 10 / C# 14 / SQLite + Dapper |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 模块定位与边界

这个模块用来描述老化测试设备的**静态物理结构**、**打包控制的分组**以及**挂载在物理节点上的逻辑通道**，并负责整套项目数据的原子落盘与并发防覆盖。

- **管什么**：项目物理拓扑树、按项目启用中间层（8 种层级组合）、一键生成规则拓扑、互斥控制组、物理节点上的逻辑通道、条码数量默认值配置、编辑草稿与原子保存。
- **不管什么**：扫码运行记录（见 [条码配置与深度优先扫码](scanning.md)）、串口/TCP 总线与模块配置（见 [项目总线、模块与连接管理](connectivity.md)）、硬件通信与实时通道状态（见 [硬件接入、运行层与仿真](device-access.md)）。

```mermaid
flowchart LR
    UI["Desktop (拓扑页 / 节点绑定页 / 控制分组页)"]
    Editor["Application (TopologyEditor / RegularTopologyPlan)"]
    Kernel["Kernel (TopologyTree / TopologyProfile / ControlGroup / ChannelTwin)"]
    Store["Persistence (TopologyProject / SqliteTopologyStore / PhysicalPositionFile)"]

    UI --> Editor
    Editor --> Kernel
    Editor -->|ITopologyProject| Store
    Store --> Kernel
```

---

## 2. 六层物理拓扑与项目级层级开关

物理节点固定采用 6 级 `NodeType` 枚举（数值直接用于 SQLite 持久化，禁止更改已有映射）：

| 枚举值 | 名称 | 是否可关闭 | 说明 |
|---|---|---|---|
| `1` | `Project` | 必选 | 项目根节点，唯一，条码数量恒为 0 |
| `2` | `Cabinet` | 必选 | 柜体 |
| `3` | `Layer` | 可选 | 层（由 `TopologyProfile.EnableLayer` 控制） |
| `4` | `Slot` | 可选 | 槽位（由 `TopologyProfile.EnableSlot` 控制） |
| `5` | `Fixture` | 可选 | 治具（由 `TopologyProfile.EnableFixture` 控制） |
| `6` | `ProductPosition` | 必选 | 产品位（叶子节点） |

三个开关形成 8 种合法路径，新建项目时确定，项目内所有节点统一遵循：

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

### 关键规则
- **标识与编号**：所有节点、控制组、通道均使用合法 **UUID v7**；同一父节点下子节点物理位置编号 `1..128`，按物理编号排序。
- **一键生成规则拓扑**：`RegularTopologyPlan` 支持为每个启用层级指定 `1..128` 数量，新建项目与空项目重新生成共用 `PopulateEmptyTree`。
- **级联删除预览**：手动把子节点数量改为 0 或缩减数量时，会级联移除被删节点的全部后代、关联通道和失效控制组成员；桌面端保存前需弹窗预览删除范围并确认。
- **空项目与手动搭树**：可通过 `TopologyProject.CreateEmpty(directory, name, profile)` 创建空项目，再用 `TopologyEditor.SetChildCount` 逐步搭建。

---

## 3. 控制组与逻辑通道

### 3.1 控制组（`ControlGroup`）
- 把若干拓扑节点连同各自的**整棵子树**打包在一起，供控制台统一启停和按组扫码。
- 成员只存直接加入的 `MemberIds`（按标识排序保存，顺序无关）；各成员子树互不重叠，因此每个物理节点**至多属于一个控制组**。
- 拓扑节点被删除时，对应成员自动清理或校验拦截，确保不残留悬空引用。

### 3.2 逻辑通道（`ChannelTwin`）
- 挂在非根物理节点（柜体至产品位）上的独立逻辑通道，由 `(Id, NodeId, Name)` 组成。
- 名称在同一物理节点下唯一，可改名；`Id` 不随显示顺序或改名变化。
- 桌面端“节点绑定”页复用拓扑页的惰性节点树，节点旁的数字是通道数。支持单节点新增/改名/删除通道，以及为选中范围内缺少通道的产品位一键补齐。

---

## 4. 应用层编辑与提交模型

`TopologyEditor` 持有项目签出的工作副本，负责把拓扑、条码默认配置、控制组、逻辑通道、总线、模块与点位表纳入同一套“编辑 → 预览 → 一次性提交 / 放弃”事务流程：

```csharp
public interface ITopologyProject
{
    TopologyTree SnapshotTree();
    BarcodeDefaultProfile GetBarcodeDefaults();
    IReadOnlyList<ControlGroup> GetControlGroups();
    IReadOnlyList<ChannelTwin> GetChannels();
    IReadOnlyList<BusDefinition> GetBuses();
    IReadOnlyList<DeviceDefinition> GetDevices();
    IReadOnlyList<PlcPoint> GetPoints();

    void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
        IReadOnlyList<ControlGroup> controlGroups, IReadOnlyList<ChannelTwin> channels,
        IReadOnlyList<BusDefinition> buses, IReadOnlyList<DeviceDefinition> devices,
        IReadOnlyList<PlcPoint> points);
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
- `ProjectTopology`：`user_version = 1` 时存在，保存一条与根 UUID 匹配的层级开关配置
- `ProjectSettings`：可选表，保存五类非根节点的默认条码数量
- `ControlGroups` / `ControlGroupMembers`：可选表，保存控制组与成员
- `ChannelTwins`：可选表，保存物理节点上的逻辑通道
- `ConnectionBuses` / `ConnectionDevices` / `ConnectionPoints`：可选表，保存总线、模块与 PLC 点位表（详见 [connectivity.md](connectivity.md)）

### 5.2 兼容与安全防线
- **旧版兼容**：`user_version = 0` 且无 `ProjectTopology` 表的旧项目按完整六层读取，打开、编辑与保存均不强制升级拓扑格式。当前不提供跨层级组合迁移或格式降级。
- **旧版点位绑定**：旧项目的 `ChannelPoints` 表把点位挂在通道上，打开时把开始写参数 1、停止写参数 0 的转成点位的“启停”功能，下次保存时删除旧表。其余的无法转换，记一条警告日志，保存后不再保留。
- **结构与损坏校验**：打开、重载与写入前均校验表结构、列数、外键和层级冲突；发现未知版本、缺表、缺列、多余列或非法开关直接中止并给出具体原因。
- **并发与防覆盖**：`ProjectAccessLock` 提供跨进程互斥锁；`TopologyProject` 写入前核对数据库基线与 `.positions.json` 字节摘要（CAS），若其他实例改过文件则拒绝覆盖并要求重载；写失败时回滚数据库并恢复位置文件。

---

## 6. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~TopologyTreeTests|FullyQualifiedName~TopologyProfileTests|FullyQualifiedName~TopologyEditorTests|FullyQualifiedName~TopologyProjectPersistenceTests|FullyQualifiedName~ControlGroupTests|FullyQualifiedName~ChannelTwinTests|FullyQualifiedName~PointFunctionTests|FullyQualifiedName~T001"
```
