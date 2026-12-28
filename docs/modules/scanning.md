# 条码配置与深度优先扫码设计

| 项 | 内容 |
|---|---|
| 状态 | 节点条码配置、默认模板、前序 DFS 扫码会话、控制组扫码、实机/仿真分目录持久化与桌面页面均已实现 |
| 日期 | 2026-12-22 |
| 技术栈 | .NET 10 / C# 14 / SQLite + Dapper |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 模块定位与边界

这个模块把**静态条码数量配置**和**动态扫码作业记录**彻底分开：

- **静态配置**（每个节点要扫几个码、各类型新增节点的默认值）随项目拓扑保存在项目库中。
- **动态扫码会话**（一次产品上架/批次扫码的实际 SN 与时间）独立落盘，每次作业生成一个单独的 SQLite 文件。

不把扫码结果写进项目库的原因：
1. 项目库保存走全树重写与跨进程基线核对，面向低频拓扑编辑，不适合扫码枪每扫一枪高频写入。
2. 拓扑后续可能改名、删节点或调整数量，历史扫码记录必须冻结当时结构、不受影响。

```mermaid
flowchart LR
    UI["Desktop (条码扫描页 / 控制台分组扫码弹窗)"]
    Service["Application (ScanSessionService)"]
    Kernel["Kernel (ScanSession / NodeScanContext)"]
    Store["Persistence (SqliteScanSessionStore)"]

    UI -->|扫码输入 / 清空节点| Service
    Service -->|1. PlanScan 校验并定位| Kernel
    Service -->|2. 先落盘事务| Store
    Service -->|3. 成功后 Fill 更新内存| Kernel
```

---

## 2. 静态条码数量配置

- `TopologyNode.BarcodeCount` 范围为 `0..64`（常量 `TopologyTree.MaxBarcodesPerNode = 64`）；`Project` 根节点恒为 `0`。
- `BarcodeDefaultProfile` 按非根节点类型保存新增节点的默认条码数量，初始全为 `0`；通过 `SetChildCount` 新增子节点时自动读取对应默认值，修改默认值不覆盖已有节点。
- 桌面端在拓扑页右侧提供单节点条码数量编辑，在顶部“条码设置”弹窗提供按节点类型的默认值设置、范围筛选（全项目或当前子树）与批量修改（[多层治具](topology.md#多层治具)项目只列出用到的级别）。

---

## 3. 前序深度优先（DFS）扫码顺序

- **遍历规则**：`TopologyTree.EnumerateDepthFirst(startNodeId)` 采用显式栈实现前序遍历——先扫父节点自己的条码，再按物理编号升序依次进入子节点。
- **跳过 0 码节点**：`BarcodeCount == 0` 的节点不生成扫描槽位，但仍继续遍历其子树。
- **扫描范围**：
  - **普通扫码**：从拓扑页当前选中节点出发（选中项目即全项目）。
  - **控制组扫码**选中上级时先用 [逻辑分区](topology.md) 汇总所有下级的成员。按物理顺序遍历各成员子树，固化选中组的标识、名称和范围。逻辑分区的排列顺序不改变扫码顺序。
- **示例**（柜体 2 码、层 0 码、槽位 1 码、治具 1 码、产品位各 2 码）：
  `柜体01#1 → 柜体01#2 → 槽位01#1 → 治具01#1 → 产品位01#1 → 产品位01#2 → 产品位02#1 → ...`

---

## 4. 扫描会话与节点快照（`ScanSession`）

`ScanSession` 与 `NodeScanContext` 位于 `Kernel`，纯内存、无 IO：

- **节点快照冻结字段**：创建会话时从拓扑复制 `NodeId`、`ParentId`、`Type`、`Name`、`Path`、`Position`、`ExpectedCount`、`DfsOrder`，之后不再变化。
- **动态数据与派生状态**：保存长度等于 `ExpectedCount` 的槽位条码与扫描时间；节点状态（`Empty` / `Partial` / `Complete`）及当前游标均实时推导，不额外落盘。

| 核心操作 | 规则 |
|---|---|
| `Create` / `Restore` | 从拓扑生成新会话，或从会话文件恢复历史会话 |
| `Cursor` | 当前聚焦节点或 DFS 顺序中的第一个空槽位；全满时为 `null` |
| `PlanScan(raw)` → `Fill(slot, value)` | 去除首尾空白后非空、且**同一会话内 SN 唯一**；先校验，待落盘成功后再改内存 |
| `ClearNode(nodeId)` | 清空该节点全部条码并把游标定位回该节点，以便重扫（不做单槽位清空） |
| `Focus(nodeId)` | 手动点选节点，优先填满该节点空槽位，填满后回到 DFS 顺序 |

### 写入一致性顺序（`ScanSessionService`）
1. 调用 `Session.PlanScan(rawValue)` 校验条码并确定目标槽位（不改内存）。
2. 调用 `IScanSessionStore.SaveBarcode(...)` 写入 SQLite 事务。
3. 落盘成功后调用 `Session.Fill(slot, value)` 更新内存。落盘失败时界面状态保持不变，直接提示重扫。

---

## 5. 会话文件目录与格式

```text
<项目目录>/
  <项目名>.db
  <项目名>.positions.json
  <项目名>.scans/
    <SessionId>.scan.db          ← 实机扫码会话（UUID v7 命名，天然按时间排序）
  <项目名>.sim-scans/
    <SessionId>.scan.db          ← 仿真扫码会话（格式相同，与实机互不续扫、不可互开）
```

### 5.1 表结构与版本
- `PRAGMA user_version` 当前为 `2`：
  - `ScanSession`：会话元信息（版本 2 新增 `ControlGroupId`、`ControlGroupName`；版本 1 旧会话无这两列，仍可兼容打开按普通会话恢复）。
  - `ScanNodes`：冻结的节点快照列表（`DfsOrder` 唯一）。
  - `ScanBarcodes`：已扫条码明细，`(NodeId, SlotIndex)` 为主键，`UNIQUE(Value)` 兜底会话内唯一。
- 同控制组存在较新会话且被其他实例占用时，不自动退回续扫更早的会话。

### 5.2 并发与落盘安全
- 创建会话先写临时文件，完成 `ScanSession` 与 `ScanNodes` 后原子重命名。
- 会话打开期间保持单条长连接，使用默认回滚日志、`synchronous = FULL` 与 `locking_mode = EXCLUSIVE`，防止同一会话文件被两个进程同时写入。
- `ReadOnlySnapshot` 以只读方式取一次会话内容后立即关闭，供 [产品监控](monitoring.md) 查询条码。

---

## 6. 当前范围

- 本期条码校验仅检查非空与会话内唯一，不做长度、前缀或正则规则校验。
- 暂未提供 MES 导出或 CSV/JSON 报表导出（后续需要时从会话 SQLite 导出视图即可）。

---

## 7. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~BarcodeCountTests|FullyQualifiedName~ScanSessionTests|FullyQualifiedName~ControlGroupScanTests"
```
