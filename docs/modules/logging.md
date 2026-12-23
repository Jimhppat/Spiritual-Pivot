# 日志与故障诊断设计

| 项 | 内容 |
|---|---|
| 状态 | Serilog 文件滚动、内存缓冲、Trace 桥接、总线状态分级记录与日志页面均已实现 |
| 日期 | 2026-12-22 |
| 技术栈 | .NET 10 / C# 14 / Serilog 4.4 / Serilog.Sinks.File 8.0 |
| 涉及工程 | `Desktop`（日志基础设施与页面）、其余各层通过标准 `System.Diagnostics.Trace` 输出 |

---

## 1. 模块定位与分层约定

日志系统让现场排查串口/TCP 故障、存储异常与未捕获崩溃有据可查，同时**保持底层工程零日志库依赖**：

- **只有 `SpiritualPivot.Desktop` 引用 Serilog**，通过 `AppLog` 统一写日志。
- `Application`、`Persistence`、`Communication`、`Drivers` 不引用 Serilog，统一通过 `Trace.TraceWarning` / `Trace.TraceError` 输出诊断，由 `TraceBridge` 自动转入 Serilog（来源记为“后台”）。
- `Trace.WriteLine`（不带级别的细粒度输出，如逐次读写）按最低 `Verbose` 级别处理，默认不记录。

```mermaid
flowchart LR
    Sub["Application / Persistence / Drivers (System.Diagnostics.Trace)"]
    Bridge["Desktop (TraceBridge)"]
    BusLog["Desktop (BusStateLogger)"]
    AppLog["Desktop (AppLog / Serilog)"]
    FileSink["按天滚动文件 (%LOCALAPPDATA%/Spiritual Pivot/logs)"]
    MemSink["LogBuffer (最近 1000 条)"]
    LogPage["Desktop (LogPage 日志页)"]

    Sub --> Bridge
    Bridge --> AppLog
    BusLog --> AppLog
    AppLog --> FileSink
    AppLog --> MemSink
    MemSink --> LogPage
```

---

## 2. 核心组件与行为

| 组件 | 职责 |
|---|---|
| `AppLog` | 初始化全局 Serilog，挂载 `TraceBridge`，捕获 `AppDomain.UnhandledException`（`Fatal` 并刷盘）与 `TaskScheduler.UnobservedTaskException`（`Error`） |
| `LogBuffer` | 线程安全的定长环形队列（容量 `1000`），每条记录分配递增 `Sequence` 供日志页增量拉取与淘汰 |
| `LogEntry` | 列表展示首行 `Summary`，详情展示完整 `Message` 与异常堆栈；级别映射为 信息 / 警告 / 错误 / 崩溃 |
| `TraceBridge` | 把底层 `TraceEvent` 按级别转入 Serilog，自动去掉 `[SpiritualPivot] ` 前缀 |
| `BusStateLogger` | 订阅 `ConnectionManager` 状态变化并去重：打开失败记 `Warning`，已连接后的意外断开、释放失败或未知故障记 `Error` 并保留原始异常堆栈 |

- `ProjectError.Show` 与 `ProjectDialog.ShowErrorAsync` 会自动调用 `AppLog`，传入异常对象即可保留完整堆栈。
- 完整日志文件按天滚动保存在 `%LOCALAPPDATA%\Spiritual Pivot\logs`，自动保留最近 **14 天**。
- 侧边栏“日志”页展示本次运行最近 1000 条记录，支持级别查看与详情排查。

---

## 3. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~LoggingTests"
```
