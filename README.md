# Spiritual Pivot

## 文档入口

| 文档 | 说明 |
|---|---|
| [架构与当前进度](docs/architecture/overview.md) | 分层依赖方向与全项目模块当前进度 |
| [物理拓扑、节点分组与逻辑通道设计](docs/modules/topology.md) | 可配六层物理拓扑（8 种组合）、控制组、温区、逻辑通道、编辑器与 SQLite/JSON 持久化 |
| [老化测试配方与脚本装载设计](docs/modules/recipes.md) | `.burnin` JSON 配方编解码、目录增删改查、外部脚本装载与默认配方目录设置 |
| [条码配置与深度优先扫码设计](docs/modules/scanning.md) | 0–64 条码配置、前序 DFS 扫码会话、控制组扫码与独立会话 SQLite 持久化 |
| [项目总线、模块与连接管理设计](docs/modules/connectivity.md) | 串口/TCP 总线配置、模块管理、PLC 点位表、独占字节管道与读取测试 |
| [项目总线与通讯连接 — 前端对接说明](docs/modules/connectivity-ui.md) | 前端接入 `IBusCommunicationService` 一键连接/断开、状态按钮对照、线程与无硬件 Mock 指南 |
| [硬件接入、运行层与仿真设计](docs/modules/device-access.md) | 驱动接口、`BusWorker` 调度、`ChannelRuntime` 运行层、实机/仿真切换与安全边界 |
| [功能库设计](docs/modules/functions.md) | 程序自动执行的动作放在哪里，以及依赖规则 |
| [产品监控与自适应看板设计](docs/modules/monitoring.md) | 监控投影、自适应排版计算、柜体胶囊滑块与看板交互 |
| [日志与故障诊断设计](docs/modules/logging.md) | Serilog 按天落盘、内存最近 1000 条缓冲、`TraceBridge` 与总线故障分级 |
| [黑匣子引擎设计](docs/modules/blackbox.md) | 结构化操作与状态跃迁记录、内存环形窗、分级刷盘保命与按天只追加 SQLite 检索 |
| [黑匣子回放与导出 — 前端对接说明](docs/modules/blackbox-ui.md) | 前端接入 `IBlackBoxQueryService` 实时回放、跨日检索、事故窗口导出与无磁盘 Mock 指南 |
| [桌面端 UI 视觉规范](docs/ui/visual-style.md) | 工业新野兽派 v2.1 配色、排版、布局与验收标准 |
| [开发与协作约束](AGENTS.md) | 架构与界面红线、类长度、注释规范与文档规矩 |

## 代码放哪

| 目录 | 内容 |
|---|---|
| `src/SpiritualPivot.Kernel` | 纯领域内核（物理拓扑、节点分组、逻辑通道、通道状态机、扫码会话模型） |
| `src/SpiritualPivot.Application` | 应用编排、端口定义、连接管理、监控投影、总线调度、运行层与仿真 |
| `src/SpiritualPivot.Persistence` | 项目 SQLite + `.positions.json`、扫码会话 SQLite、跨进程访问锁 |
| `src/SpiritualPivot.Communication` | 串口与 TCP 字节管道传输适配 |
| `src/SpiritualPivot.Drivers` | 按目录加载独立驱动库，转发点位的读写、识别和扫描，不含具体型号 |
| `src/SpiritualPivot.Functions` | 功能库，存放程序自动执行的动作，目前还没有功能 |
| `src/SpiritualPivot.Desktop` | Avalonia 桌面界面、ViewModel、自定义控件与 Serilog 日志基础设施 |
| `tests/SpiritualPivot.Kernel.Tests` | 全层自动化单元测试与契约回归测试（xUnit） |

## 构建、测试与发布

需要 `.NET 10 SDK`。桌面项目的构建与发布产物统一输出到根目录 `Program` 文件夹。

```powershell
# 全解决方案构建与测试
dotnet build SpiritualPivot.slnx
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj

# 桌面端 Debug / Release 构建（输出到 Program\Debug 与 Program\Release）
dotnet build .\src\SpiritualPivot.Desktop\SpiritualPivot.Desktop.csproj -c Debug
dotnet build .\src\SpiritualPivot.Desktop\SpiritualPivot.Desktop.csproj -c Release

# 框架依赖发布（输出到 Program\Release\publish）
dotnet publish .\src\SpiritualPivot.Desktop\SpiritualPivot.Desktop.csproj -c Release

# Windows x64 自包含发布（输出到 Program\Release\win-x64，目标电脑无需预装 .NET）
dotnet publish .\src\SpiritualPivot.Desktop\SpiritualPivot.Desktop.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true
```

## 日志位置

侧边栏“日志”页展示本次运行最近 1000 条记录；完整日志按天写入 `%LOCALAPPDATA%\Spiritual Pivot\logs`，保留 14 天。详见 [日志与故障诊断设计](docs/modules/logging.md)。
