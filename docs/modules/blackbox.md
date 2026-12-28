# 黑匣子引擎设计

| 项 | 内容 |
|---|---|
| 状态 | 内核模型与环形窗、异步引擎、按天 SQLite 存储、全业务采集适配、回放查询与 JSON/CSV 导出服务均已实现；侧边栏“黑匣子”页面已接入，见 [前端对接说明](blackbox-ui.md) |
| 日期 | 2026-12-23 |
| 技术栈 | .NET 10 / C# 14 / SQLite + Dapper |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 模块定位与边界

黑匣子（Flight Recorder）用于**事故定责、操作审计与现场时间线复盘**，与面向研发排错的文本日志 [logging.md](logging.md) 职责分离：

- **管什么**：记录系统启停、驱动加载、实机/仿真切换、项目保存、人工操作（开关机/组启停）、扫码动作、总线连接故障、单模块失联与恢复、寄存器读取测试、总线设备扫描、通道目标下发与阶段跃迁；提供严格单调序号、内存环形现场窗、分级刷盘、按天只追加 SQLite 检索与 JSON/CSV 事故快照导出。
- **不管什么**：不替代 Serilog 文本堆栈日志，也不高频落盘正常轮询心跳（采用边缘触发，仅记录状态跃迁与异常）。

```mermaid
flowchart LR
    Hooks["业务采集适配 (Program / MainWindow / BusPower / BusStateLogger / BusLatency / Connection / Console / Scan / ChannelRuntime)"]
    Engine["Application (BlackBoxEngine: 非阻塞入队 + 分级刷盘 + 实时通知)"]
    Query["Application (BlackBoxQueryService + BlackBoxFormatter)"]
    Kernel["Kernel (BlackBoxEvent / BlackBoxRing: 纯内存零 IO)"]
    Store["Persistence (SqliteBlackBoxStore + FileBlackBoxExporter)"]

    Hooks -->|IBlackBoxRecorder.Record| Engine
    Engine --> Kernel
    Engine -->|IBlackBoxSink| Store
    Query --> Engine
    Query -->|IBlackBoxQuery / IBlackBoxExporter| Store
```

---

## 2. 内核模型（`SpiritualPivot.Kernel.BlackBox`）

- **`BlackBoxCategory`**：`System(1)`、`Project(2)`、`Operation(3)`、`Scan(4)`、`Control(5)`、`Bus(6)`。
- **`BlackBoxSeverity`**：`Info(1)`、`Warning(2)`、`Fault(3)`、`Critical(4)`。
- **`BlackBoxEvent`**：不可变记录，包含 `Sequence`（单次运行内严格递增）、`RunId`（UUID v7）、`UtcAt` + `MonoTicks`（防修改系统时间打乱先后）、`IsSimulated`（隔离实机与仿真）、`ProjectId`、`Category`、`Severity`、`Action`、`TargetId`、`TargetName`、`Summary`、`DetailJson`。
- **`BlackBoxRing`**：纯内存定长环形窗（默认保留最近 `2000` 条），支持 `Snapshot()`、`CaptureTail(count)`、`CaptureWindow(centerSequence, before, after)` 和 `GetByTarget(targetId)`。

---

## 3. 引擎调度、刷盘与保命策略（`BlackBoxEngine`）

- **纳秒级非阻塞写入**：`Record(...)` 在锁内分配序号并同步更新 `BlackBoxRing`，入队后立即返回，在锁外派发 `Recorded` 实时通知（单个订阅方异常隔离记录，不影响采集），绝不阻塞 UI 或总线轮询。
- **分级刷盘**：
  - 常规 `Info` / `Warning` 事件攒够 `64` 条或每 `200 ms` 批量落盘一次。
  - 人工操作（`Category == Operation`）与故障/严重事件（`Severity >= Fault`）标记为高优（`IsPriority`），**立即触发刷盘**。
- **过载与磁盘故障保命**：
  - 常规队列与高优队列分离（默认 `4096` / `2048`）；队列满或磁盘临时异常时优先丢弃常规 `Info` 事件，**死保人工操作与故障记录**，并在恢复落盘时自动补记一条 `BlackBox.Dropped` 警告事件，绝不静默丢数据。
  - 落盘失败后进入退避等待，不空转 CPU；恢复后自动续写。
- **退出与崩溃抢救**：正常退出调用 `DisposeAsync()` 刷空队列再关库；未处理异常触发时调用 `FlushSync(1s)` 抢救遗言事件。

---

## 4. 存储、回放查询与快照导出

- **按天 SQLite 存储（`SqliteBlackBoxStore`）**：
  - 默认目录：`%LOCALAPPDATA%\Spiritual Pivot\blackbox\`，按事件 UTC 日期自动分库为 `yyyy-MM-dd.bb.db`（WAL 模式，`INSERT OR IGNORE` 幂等追加）。
  - 独立于项目拓扑库 `<项目名>.db`，既能记录未打开项目时的系统/设置操作，也不干扰项目拓扑的跨进程锁。
  - 内置 `IX_BlackBox_UtcAt`、`IX_BlackBox_Project`、`IX_BlackBox_Target` 三个索引，通过 `IBlackBoxQuery.QueryAsync(BlackBoxQueryFilter)` 支持按时间段、项目、目标对象、分类、最低级别、实机/仿真与关键字跨日检索。
- **统一前端服务与导出（`BlackBoxQueryService` / `FileBlackBoxExporter`）**：
  - 向上暴露单一接口 `IBlackBoxQueryService`，查询历史前自动 `FlushAsync()` 保证刚发生的事件立即可查。
  - 支持将任意事件列表或故障前后窗口原子导出为可读 JSON（UTF-8 无 BOM）或 Excel 兼容 CSV（UTF-8 带 BOM + RFC 4180 转义）。详细对接方式见 [黑匣子前端对接说明](blackbox-ui.md)。

---

## 5. 当前已接通的采集点

| 来源 | 动作标识 | 级别 |
|---|---|---|
| `Program` / `App` / `AppBlackBox` | `System.Start`、`System.Exit`、`System.UnhandledException`、`Auth.StoreFailed` | `Info` / `Critical` |
| `AuthSession` | `Auth.Login`、`Auth.Switched`、`Auth.LoginFailed`、`Auth.UserCreated`、`Auth.UserUpdated`、`Auth.UserDeleted` | `Info` / `Warning` |
| `RunModeSwitch` | `System.ModeSwitched` | `Info` |
| `ConnectionPageViewModel` / `MainWindow` | `System.DriversLoaded`、`System.DriversLoadFailed` | `Info` / `Warning` / `Fault` |
| `MainWindow` / `ConnectionPageViewModel` | `Project.Opened`、`Project.Saved`、`Project.DevicesAdded` | `Info` |
| `PointTablePageViewModel` | `Project.PointsImported` | `Info` / `Warning` |
| `RecipePageViewModel` | `Recipe.Created`、`Recipe.Updated`、`Recipe.Deleted`、`Recipe.Loaded`、`Recipe.LoadFailed` | `Info` / `Warning` |
| `PointSender` | `Point.Sent` | `Info` / `Warning` |
| `BusPowerViewModel` | `Power.On`、`Power.Off` | `Info` / `Warning` / `Fault` |
| `BusStateLogger` | `Bus.Connected`、`Bus.Disconnected`、`Bus.Faulted` | `Info` / `Warning` / `Fault` |
| `BusLatencyMonitor`（边缘触发） | `Device.PingFailed`、`Device.PingRecovered`、`Bus.LatencyMonitorStopped` | `Info` / `Warning` / `Fault` |
| `ConnectionPageViewModel` | `Bus.RegisterProbe`、`Bus.DeviceScan` | `Info` / `Warning` |
| `ConsoleGroupItemViewModel` | `Group.Start`、`Group.Stop` | `Info` |
| `GroupRunner` | `Group.StateChanged`（控制组状态切换，故障带原因） | `Info` / `Fault` |
| `ConsoleViewModel` | `Group.Recipe`（选择或清除配方） | `Info` |
| `ConsolePointItemViewModel` | `Point.Start`、`Point.Stop` | `Info`，失败为 `Warning` |
| `ResetItemViewModel` | `Point.Reset` | `Info`，失败为 `Warning` |
| `ScanSessionService` | `Scan.Recorded`、`Scan.Cleared` | `Info` / `Warning` |
| `ChannelRuntime`（边缘触发） | `Channel.TargetRequested`、`Channel.PhaseChanged`（关断未确认断线升为 `Critical`） | `Info` / `Fault` / `Critical` |

---

## 6. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~BlackBox|FullyQualifiedName~KernelBoundaryTests"
```
