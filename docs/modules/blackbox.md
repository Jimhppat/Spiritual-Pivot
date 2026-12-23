# 黑匣子引擎设计

| 项 | 内容 |
|---|---|
| 状态 | 内核模型与环形窗、异步引擎、按天 SQLite 存储、核心汇聚点埋点与单元测试均已实现；回放界面按需另建 |
| 日期 | 2026-12-23 |
| 技术栈 | .NET 10 / C# 14 / SQLite + Dapper |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 模块定位与边界

黑匣子（Flight Recorder）用于**事故定责、操作审计与现场时间线复盘**，与面向研发排错的文本日志 [logging.md](logging.md) 职责分离：

- **管什么**：记录系统启停、实机/仿真切换、项目保存、人工操作（开关机/组启停）、扫码动作、总线连接故障、通道目标下发与阶段跃迁；提供严格单调序号、内存环形现场窗、分级刷盘与按天只追加 SQLite 检索。
- **不管什么**：不替代 Serilog 文本堆栈日志，也不高频落盘每 200 ms 的正常轮询数值（采用边缘触发，仅记录状态跃迁与异常）。

```mermaid
flowchart LR
    Hooks["业务汇聚点 (Program / MainWindow / BusPower / BusStateLogger / Console / Scan / ChannelRuntime)"]
    Engine["Application (BlackBoxEngine: 非阻塞入队 + 单消费者批量刷盘)"]
    Kernel["Kernel (BlackBoxEvent / BlackBoxRing: 纯内存零 IO)"]
    Store["Persistence (SqliteBlackBoxStore: 按天只追加 SQLite + 跨日查询)"]

    Hooks -->|IBlackBoxRecorder.Record| Engine
    Engine --> Kernel
    Engine -->|IBlackBoxSink| Store
```

---

## 2. 内核模型（`SpiritualPivot.Kernel.BlackBox`）

- **`BlackBoxCategory`**：`System(1)`、`Project(2)`、`Operation(3)`、`Scan(4)`、`Control(5)`、`Bus(6)`。
- **`BlackBoxSeverity`**：`Info(1)`、`Warning(2)`、`Fault(3)`、`Critical(4)`。
- **`BlackBoxEvent`**：不可变记录，包含 `Sequence`（单次运行内严格递增）、`RunId`（UUID v7）、`UtcAt` + `MonoTicks`（防修改系统时间打乱先后）、`IsSimulated`（隔离实机与仿真）、`ProjectId`、`Category`、`Severity`、`Action`、`TargetId`、`TargetName`、`Summary`、`DetailJson`。
- **`BlackBoxRing`**：纯内存定长环形窗（默认保留最近 `2000` 条），支持 `Snapshot()`、`CaptureTail(count)`、`CaptureWindow(centerSequence, before, after)` 和 `GetByTarget(targetId)`。

---

## 3. 引擎调度、刷盘与保命策略（`BlackBoxEngine`）

- **纳秒级非阻塞写入**：`Record(...)` 在锁内分配序号并同步更新 `BlackBoxRing`，入队后立即返回，绝不阻塞 UI 或总线轮询。
- **分级刷盘**：
  - 常规 `Info` / `Warning` 事件攒够 `64` 条或每 `200 ms` 批量落盘一次。
  - 人工操作（`Category == Operation`）与故障/严重事件（`Severity >= Fault`）标记为高优（`IsPriority`），**立即触发刷盘**。
- **过载与磁盘故障保命**：
  - 常规队列与高优队列分离（默认 `4096` / `2048`）；队列满或磁盘临时异常时优先丢弃常规 `Info` 事件，**死保人工操作与故障记录**，并在恢复落盘时自动补记一条 `BlackBox.Dropped` 警告事件，绝不静默丢数据。
  - 落盘失败后进入退避等待，不空转 CPU；恢复后自动续写。
- **退出与崩溃抢救**：正常退出调用 `DisposeAsync()` 刷空队列再关库；未处理异常触发时调用 `FlushSync(1s)` 抢救遗言事件。

---

## 4. 按天 SQLite 存储与检索（`SqliteBlackBoxStore`）

- 默认目录：`%LOCALAPPDATA%\Spiritual Pivot\blackbox\`，按事件 UTC 日期自动分库为 `yyyy-MM-dd.bb.db`（WAL 模式，`INSERT OR IGNORE` 幂等追加）。
- 独立于项目拓扑库 `<项目名>.db`，既能记录未打开项目时的系统/设置操作，也不干扰项目拓扑的跨进程锁。
- 内置 `IX_BlackBox_UtcAt`、`IX_BlackBox_Project`、`IX_BlackBox_Target` 三个索引，通过 `IBlackBoxQuery.QueryAsync(BlackBoxQueryFilter)` 支持按时间段、项目、目标对象、分类、最低级别与实机/仿真跨日检索。

---

## 5. 当前已接通的记录点

| 来源 | 动作标识 | 级别 |
|---|---|---|
| `Program` / `AppBlackBox` | `System.Start`、`System.Exit`、`System.UnhandledException` | `Info` / `Critical` |
| `RunModeSwitch` | `System.ModeSwitched` | `Info` |
| `MainWindow` | `Project.Opened`、`Project.Saved` | `Info` |
| `BusPowerViewModel` | `Power.On`、`Power.Off` | `Info` / `Warning` / `Fault` |
| `BusStateLogger` | `Bus.Connected`、`Bus.Disconnected`、`Bus.Faulted` | `Info` / `Warning` / `Fault` |
| `ConsolePageViewModel` | `Group.Start`、`Group.Stop` | `Info` |
| `ScanSessionService` | `Scan.Recorded`、`Scan.Cleared` | `Info` / `Warning` |
| `ChannelRuntime` | `Channel.TargetRequested`、`Channel.PhaseChanged`（关断未确认断线升为 `Critical`） | `Info` / `Fault` / `Critical` |

---

## 6. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~BlackBoxTests|FullyQualifiedName~KernelBoundaryTests"
```
