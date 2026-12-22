# T005 节点条码配置与深度优先扫描会话设计

**状态：已实现（第 8 节待定项均按默认方案）**　分支 `feature/node-barcode-scan`（基于 `develop@8271a16`）

## 1. 需求

1. Project 不需要条码。Cabinet、Layer、Slot、Fixture、ProductPosition 五类节点每个都可以有 0..64 个 SN 条码。
2. 数量按**节点实例**配置，同类型的不同节点也可以不同。0 表示该节点不扫码。
3. 扫描按深度优先（DFS）顺序推进。
4. 扫描结果属于动态数据。每个节点有一份自己的快照（独立的扫描上下文），可以单独重扫、清空、续扫。
5. 确定快照的保存格式。

原则：沿用现有 Kernel / Application / Persistence 分层和已有依赖（SQLite + Dapper），不引入新库，不做规则引擎、插件这类扩展点。

## 2. 两类数据，两个归宿

| | 条码数量（静态配置） | 扫描结果（动态数据） |
|---|---|---|
| 含义 | 某节点“应该扫几个码” | 某次作业中“实际扫到了什么” |
| 变化频率 | 低，编辑拓扑时修改 | 高，每扫一枪写一次 |
| 生命周期 | 跟项目走 | 跟一次扫描作业走，可归档、可删除 |
| 存放 | 项目 SQLite `TopologyNodes` 表新增一列 | 每次作业一个独立的会话文件 |

不把扫描结果写进项目库，原因有三：

- 项目库每次保存都走 `ExecuteWrite` 全流程（跨进程锁、JSON CAS 核对、`ReplaceAllNodes`）。这条链路是为低频编辑设计的，不适合每枪写入。
- 项目库有严格的表结构校验（`SqliteTopologyStore.ValidateSchema`），混入运行数据会让它变复杂。
- 拓扑以后可能被修改（删节点、改名、改数量），历史扫描记录必须不受影响。

## 3. 条码数量配置（静态）

### 3.1 Kernel

- `TopologyTree` 新增常量 `MaxBarcodesPerNode = 64`。
- `TopologyNode` 新增 `int BarcodeCount { get; private set; }`，构造函数增加参数（默认 0）：
  - 范围 0..64，越界抛 `ArgumentOutOfRangeException`；
  - `Project` 的值必须为 0；
  - `Clone()` 带上该值。
- `TopologyTree.SetBarcodeCount(Guid nodeId, int count)`：Project 节点抛异常，其余校验范围后写入。
- `ValidateStructure` 增加同样的范围和 Project=0 校验。

### 3.2 Application

- `TopologyEditor.SetBarcodeCount(nodeId, count)`：先 `EnsureSessionEditable()`，再调用 Kernel，并设置 `_hasChanges = true`。沿用现有的“签出快照，修改，Save 一次提交”流程，不新增保存通道。
- `TopologyEditor.SetBarcodeCount(nodeIds, count)`：批量设置前先完整校验目标集合，任一目标非法时整批不修改。
- `BarcodeDefaultProfile` 按节点类型保存新增节点默认值。通过 `SetChildCount` 新增的子节点读取对应类型默认值。
- 默认值变化不覆盖已有节点。已有节点通过批量设置或单节点编辑显式修改。

### 3.3 Persistence

- `TopologyNodes` 增加一列：

  ```sql
  BarcodeCount INTEGER NOT NULL DEFAULT 0,
  CHECK (BarcodeCount BETWEEN 0 AND 64),
  CHECK (Type <> 1 OR BarcodeCount = 0)
  ```

- `InsertNode`、`SelectAllNodesSql`、`TopologyNodeRow` 加这个字段。`Save` 走的是 `ReplaceAllNodes`，不需要额外的 UPDATE 语句。
- `ValidateSchema`：期望列数 4 改为 5，并校验新列。
- `TopologyProject.HaveSameNodes` 比较 `BarcodeCount`，确保写入前的基线核对能发现外部修改。
- `ValidateSnapshotImmutableAttributes` **不**限制 `BarcodeCount`，它是可修改属性。
- 物理编号 JSON（`*.positions.json`）**不变**。
- 项目 SQLite 增加 `ProjectSettings` 表，保存五类非根节点的默认条码数量。缺少该表的旧项目按全 0 默认值打开，首次保存时补齐。
- 已有 4 列的旧项目库怎么处理，见第 8 节待定项 B。

### 3.4 Desktop

拓扑页右侧节点详情区增加一个“条码数量”数值框（0..64）。选中 Project 时隐藏。修改走 `TopologyEditor.SetBarcodeCount`，和现有“保存”按钮一起提交。顶部“条码设置”对话框提供五类节点默认值、项目或当前子树范围、节点类型筛选与批量设置。

## 4. 深度优先扫描顺序

### 4.1 规则

- **前序 DFS**：先扫父节点自己的条码，再依次进入子节点。
- 同一父节点下的子节点按**物理编号升序**排列（`TopologyTree.GetPosition`），不按名称或 UUID 排。
- `BarcodeCount = 0` 的节点**不产生扫描位**，但仍然继续遍历它的子节点。
- 每个节点内部有槽位 `1..BarcodeCount`，按顺序扫。
- 扫描范围可以从任意节点开始，即只扫这个节点所在的子树（例如只扫一个治具）。默认从 Project 开始，也就是全项目。

示例（柜体 2 码、层 0 码、槽位 1 码、治具 1 码、产品位各 2 码）：

```
柜体01#1 → 柜体01#2
  （层01 不扫）
    槽位01#1
      治具01#1
        产品位01#1 → 产品位01#2
        产品位02#1 → 产品位02#2
    槽位02#1 → …
```

### 4.2 实现

在 `TopologyTree` 上加一个迭代器，用显式栈实现，不用递归，和现有 BFS 代码风格保持一致：

```csharp
public IEnumerable<TopologyNode> EnumerateDepthFirst(Guid startNodeId)
// 栈：压入子节点时按物理编号降序压，出栈即为升序
```

扫描会话只在**创建时**调用一次，把结果固化成有序列表（见 5.2 的 `DfsOrder`）。续扫时直接用这个固化顺序，不重新遍历当前拓扑。

## 5. 节点快照 / 扫描会话（动态）

### 5.1 概念

- **扫描会话（ScanSession）**：一次扫描作业，例如一批产品上架。对应一个会话文件。
- **节点扫描上下文（NodeScanContext）**：会话中每个 `BarcodeCount > 0` 的节点各有一个，也就是你说的“节点快照”。它分两部分：
  - **冻结配置**：创建会话时从拓扑复制，之后不再变化。包括 NodeId、ParentId、Type、Name、Path（如 `柜体01 / 层01 / 槽位01`）、Position、ExpectedCount（当时的 BarcodeCount）、DfsOrder。
  - **动态数据**：`string?[] Barcodes`（长度 = ExpectedCount）以及每个槽位的扫描时间。
  - **派生状态**：`Empty`、`Partial`、`Complete`，由已填槽位数计算得出，不存储。

之所以“冻结”：以后拓扑被改名、删节点或改条码数量，旧会话依然能完整还原当时的情况，不依赖项目库。

### 5.2 行为（Kernel，纯内存，无 IO）

| 操作 | 说明 |
|---|---|
| `Create(tree, startNodeId)` | DFS 生成上下文列表，所有槽位为空 |
| `Restore(contexts, barcodes)` | 从会话文件重建 |
| `Cursor` | DFS 顺序中**第一个空槽位**（NodeId, SlotIndex），全部扫完时为 null |
| `Validate(value)` | 去除首尾空白后不能为空；同一会话内不能重复（见待定项 A） |
| `PlanScan(raw)` → `Fill(slot, value)` | 先校验并确定槽位（不改状态），落盘成功后再写入 |
| `ClearNode(nodeId)` | 清空该节点全部条码并选中它，其他节点不受影响（不做单槽位清空） |
| `Focus(nodeId)` | 手动选中节点：游标优先落在它的第一个空槽位，扫满后回到 DFS 顺序 |

游标不存储，每次由“第一个空槽位”推导。这样清空某个节点后，游标会自动回到那里；续扫也不需要额外记录状态。

### 5.3 写入顺序（Application）

`ScanSessionService` 协调 Kernel 和存储端口 `IScanSessionStore`（模式与 `ITopologyProject` 相同）：

1. Kernel 校验条码并确定目标槽位；
2. **先落盘**：`store.SaveBarcode(nodeId, slot, value, scannedAt)`；
3. 落盘成功后**再改内存**：`session.Fill(...)`。

落盘失败时内存不变，界面上提示重扫即可，不会出现“界面显示已扫但文件里没有”的情况。

## 6. 快照文件格式：每个会话一个 SQLite 文件

### 6.1 方案对比

| 方案 | 每枪写入代价 | 断电安全 | 查重 | 文件数量 | 结论 |
|---|---|---|---|---|---|
| 每个节点一个 JSON | 小 | 需要自己实现临时文件 + 替换 | 要读全部文件 | 节点多时成千上万个小文件 | ✗ |
| 每个会话一个 JSON | 整个文件重写，O(n) | 需要临时文件 + 替换 | 内存中 | 1 | 数据量小时可行，规模变大后变慢 |
| JSON Lines 追加 | 小 | 末行可能写半截，需要自己修复 | 回放时 | 1 | 清空、重扫要追加“撤销”记录，读取逻辑变复杂 |
| **每个会话一个 SQLite** | 一条 INSERT | 事务保证 | `UNIQUE` 索引直接拦截 | 1 | **✓ 推荐** |

选 SQLite 的理由：

- **零新依赖**：Microsoft.Data.Sqlite + Dapper 已经在 Persistence 里，`SqliteGuidTypeHandler`、`OpenConnection` 等写法可以直接复用。
- 每扫一枪只需一个小事务，断电后要么有这条记录，要么没有。
- 重复 SN 由数据库唯一索引兜底，内存校验之外再多一道防线。
- “单个节点的快照”就是 `WHERE NodeId = ?` 查出来的那几行。逻辑上每个节点独立，物理上放在同一个文件里，避免小文件泛滥。
- 一个会话一个文件，归档、拷贝、删除都很直接，也不会让项目库无限增长。

如果将来要对接 MES 或导出报告，从会话库**导出** JSON/CSV 即可。导出只是一种视图，不作为存储格式。

### 6.2 位置与命名

```
<项目目录>/
  <项目名>.db                  ← 拓扑（已有）
  <项目名>.positions.json      ← 物理编号（已有）
  <项目名>.scans/
    <SessionId>.scan.db        ← 每个会话一个文件，SessionId 用 UUID v7（文件名天然按时间排序）
  <项目名>.sim-scans/          ← 仿真的扫描会话，文件格式相同
```

仿真与实机的会话互不续扫，也不能在另一种方式下打开。

### 6.3 表结构

`PRAGMA user_version` 用作格式版本号。当前为 2：控制组扫码在 `ScanSession` 增加 `ControlGroupId`、`ControlGroupName` 两列；版本 1 的文件没有这两列，仍可打开并按普通会话恢复。

```sql
CREATE TABLE ScanSession (            -- 只有一行
    SessionId    TEXT NOT NULL PRIMARY KEY,
    ProjectId    TEXT NOT NULL,       -- 来源项目根节点 Id
    ScopeNodeId  TEXT NOT NULL,       -- DFS 起点；控制组会话为第一棵子树的根节点
    CreatedAt    TEXT NOT NULL,       -- ISO 8601 UTC
    ControlGroupId   TEXT NULL,       -- 版本 2：所属控制组，按节点范围创建的会话为空
    ControlGroupName TEXT NULL        -- 版本 2：创建时的控制组名称
);                                    -- 是否完成由“是否还有空槽位”推导，不存储

CREATE TABLE ScanNodes (              -- 节点快照：冻结配置
    NodeId        TEXT NOT NULL PRIMARY KEY,
    ParentId      TEXT NULL,
    Type          INTEGER NOT NULL CHECK (Type BETWEEN 2 AND 6),
    Name          TEXT NOT NULL,
    Path          TEXT NOT NULL,
    Position      INTEGER NOT NULL CHECK (Position BETWEEN 1 AND 128),
    ExpectedCount INTEGER NOT NULL CHECK (ExpectedCount BETWEEN 1 AND 64),
    DfsOrder      INTEGER NOT NULL UNIQUE
);

CREATE TABLE ScanBarcodes (           -- 节点快照：动态数据
    NodeId    TEXT NOT NULL REFERENCES ScanNodes(NodeId),
    SlotIndex INTEGER NOT NULL CHECK (SlotIndex >= 1),
    Value     TEXT NOT NULL CHECK (length(Value) > 0),
    ScannedAt TEXT NOT NULL,
    PRIMARY KEY (NodeId, SlotIndex),
    UNIQUE (Value)                    -- 会话内 SN 唯一（见待定项 A）
);
```

`SlotIndex <= ExpectedCount` 这条跨表约束由 Kernel 校验，不写触发器。

### 6.4 并发与连接

- 会话打开期间保持**一条长连接**，使用默认回滚日志（不产生 -wal/-shm 附属文件）并设置 `synchronous=FULL`，每枪一个短事务。
- 打开时设置 `locking_mode=EXCLUSIVE`，同一个会话文件不能被第二个程序同时写入。不再另外写锁。
- 创建会话时先写到临时文件，填好 `ScanSession` 和 `ScanNodes` 后再重命名为正式文件，沿用 `TopologyProject.Create` 的做法。

## 7. 代码落点

```
src/SpiritualPivot.Kernel/
  Topology/TopologyNode.cs          + BarcodeCount
  Topology/TopologyTree.cs          + MaxBarcodesPerNode, SetBarcodeCount, EnumerateDepthFirst, 校验
  Scanning/NodeScanContext.cs       新增：冻结配置 + 槽位数组 + 派生状态
  Scanning/ScanSession.cs           新增：Create/Restore/Cursor/Validate/Fill/Clear/Select
src/SpiritualPivot.Application/
  Topology/TopologyEditor.cs        + SetBarcodeCount
  Scanning/IScanSessionStore.cs     新增：存储端口
  Scanning/ScanSessionService.cs    新增：先落盘再改内存
src/SpiritualPivot.Persistence/
  SqliteTopologyStore.cs            + BarcodeCount 列与校验
  TopologyProject.cs                HaveSameNodes 比较 BarcodeCount
  SqliteScanSessionStore.cs         新增：会话文件的创建、打开、写入
src/SpiritualPivot.Desktop/
  拓扑页节点详情：条码数量输入
  扫描页（第三阶段，界面另行设计，遵循 docs/ui/visual-style.md）
```

新增 7 个源文件（另有 `Desktop/ViewModels/ScanPageViewModel.cs`、`Desktop/Views/ScanPage.axaml(.cs)` 三个界面文件），其余为在已有文件上修改。

扫描页入口在侧边抽屉“条码扫描”。进入前若拓扑有未保存修改会先提示保存；新建会话的范围取拓扑页当前选中的节点（选中项目即整个项目）。

### 实施阶段（每阶段一次提交，均带测试）

1. **条码数量配置**：Kernel、Editor、Persistence、拓扑页输入框。测试覆盖边界值 0/64/65/-1、Project 拒绝、保存后重新打开数值一致、外部篡改能被基线核对发现。
2. **DFS 与扫描会话**：`EnumerateDepthFirst`、`ScanSession`、`SqliteScanSessionStore`、`ScanSessionService`。测试覆盖顺序（含 0 码节点被跳过但子节点保留）、重复 SN、清空节点后游标回退、关闭后续扫、拓扑修改不影响旧会话。
3. **扫描页 UI**：扫码枪键盘输入、当前节点高亮、节点状态列表、单节点重扫。

## 8. 待定项（均已按默认方案实现）

| # | 问题 | 默认方案 |
|---|---|---|
| A | SN 唯一性范围：会话内 / 整个项目所有会话 / 不校验 | 会话内唯一 |
| B | 已有 4 列的旧项目库：打开时自动补列（`ALTER TABLE ADD COLUMN`，默认 0）/ 不兼容，要求重建 | 目前仍在开发期，若没有需要保留的项目，选“不兼容”，代码最少 |
| C | DFS 是前序（先扫柜体码再扫产品）还是后序（先扫产品码最后扫柜体） | 前序 |
| D | 是否需要 SN 格式校验（长度、前缀、正则） | 本期不做，只校验非空和不重复 |
| E | 新增子节点的条码数量：默认 0 / 复制同级第一个节点的值 | 按节点类型读取 `BarcodeDefaultProfile`，初始配置全部为 0 |
