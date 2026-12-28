# Spiritual Pivot 架构

## 1. 核心是什么

核心（`SpiritualPivot.Kernel`）相当于电脑的 CPU。

CPU 不管外面插的是哪种电源、PLC、串口还是数据库，只规定数据结构和业务规则，谁按接口接进来，就能和它协作。Spiritual Pivot 的核心也一样：**不碰文件、网络、线程、硬件地址和界面，只管领域模型和状态计算。**

## 2. 分层与依赖方向

```mermaid
flowchart LR
    Desktop["Desktop (Avalonia 桌面界面 / 日志 / 组装)"]
    Persistence["Persistence (SQLite + JSON 持久化 / 点位表 Excel)"]
    Communication["Communication (串口 / TCP 字节管道)"]
    Drivers["Drivers (驱动库加载 / 读取测试 / 扫描)"]
    Functions["Functions (功能库：程序自动执行的动作)"]
    Library["DeviceLibrary (独立驱动库，运行时按目录加载)"]
    Application["Application (编辑 / 扫码 / 监控 / 连接 / 总线调度 / 仿真)"]
    Kernel["Kernel (纯领域内核：拓扑 / 节点分组 / 通道 / 扫码)"]

    Desktop --> Application
    Desktop --> Persistence
    Desktop --> Communication
    Desktop --> Drivers
    Desktop --> Functions
    Persistence --> Application
    Persistence --> Kernel
    Communication --> Application
    Drivers --> Application
    Functions --> Application
    Drivers --> Library
    Application --> Kernel
```

三条铁律：
1. **`Kernel` 零外部依赖**：只用基础库数据类型，不碰 `System.IO`、`System.Net`、`System.Threading` 和原生 DLL（由 `KernelBoundaryTests` 自动检查）。
2. **适配器互不依赖**：`Persistence`、`Communication`、`Drivers`、`Functions` 各自向 `Application` 靠拢，彼此不引用，统一在 `Desktop` 组装。
3. **换硬件或换界面不改内核**：新增设备只需在独立驱动库加驱动，不改 `Kernel` 和 `BusWorker`，主程序也不用重新编译。

## 3. 当前模块与进度

| 模块 | 文档 | 当前进度 |
|---|---|---|
| 物理拓扑、节点分组与逻辑通道 | [docs/modules/topology.md](../modules/topology.md) | 按项目启用层、槽位和治具，治具最多套五层，同一项目内层数可以不同。控制组和温区各自分级。通道先选功能，再映射到能做该功能的模块的某一路。PLC 点位可归属物理节点或逻辑分区，随项目保存 |
| 老化测试配方与脚本装载 | [docs/modules/recipes.md](../modules/recipes.md) | 机种配方模型（引用独立测试流程 `flowId`、纯硬件模块命名参数包 `ParameterPacks`、串行屏障时序组 `ScheduleGroups` 含组内重复/嵌套循环与可选组总时长、以及外层总测试时长 `TotalDuration` 回绕截断）、`.burnin` v1/v3 编解码（兼容读取 v2）、参数编辑器/时序编辑器双区页面、无滚动条全景运行时间轴与点击弹出的独立时间轴详情窗体（节点交互高亮、完整模块参数与绑定流程动作实时联动）、外部脚本装载与默认目录设置已实现；**挂载运行待后续接入** |
| 测试流程配置与参数契约 | [docs/modules/steps.md](../modules/steps.md) | 内核只读分类内置目录（电源：上电/下电；电子负载：拉载/卸载；PLC：吸合/断开；流程控制：可选指令间延时 `wait` 与单顶层工作驻留锚点 `hold`，对产线只读；循环容器）、[流程功能库维护指南](../modules/flow-function-maintenance.md)、独立复用 `TestFlow`（含 `SplitPhases()` 启动/保持/收尾三段拆分）与 `.flow` v1 持久化、多轨时间轴投影 `FlowTimeline`、侧边栏“测试流程”搭积木编排页、引用删除保护与参数契约已实现；**与模块对接运行待接入** |
| 条码配置与深度优先扫码 | [docs/modules/scanning.md](../modules/scanning.md) | 0–64 条码配置、前序 DFS 扫码会话、按控制组扫码、实机/仿真分目录独立 SQLite 持久化与扫码页均已实现 |
| 项目总线、模块与连接管理 | [docs/modules/connectivity.md](../modules/connectivity.md) | 串口/TCP 总线与模块持久化、从独立驱动库读取型号、PLC 点位表页（增删改查、Excel 导入导出、读取实际值与下发）、参数设定页、单会话独占管道、`PointProbe` 读取测试、扫描设备与控制栏 [开机、关机、指示灯与应答延迟](../modules/connectivity-ui.md) 已就绪；待真机联调 |
| 硬件接入、运行层与仿真 | [docs/modules/device-access.md](../modules/device-access.md) | 已实现控制组命令解析、范围冲突检查、通道仿真与单点启停。**控制组写入 PLC、多总线装配与真实通道驱动待实现** |
| 控制组自检与老化 | [docs/modules/group-run.md](../modules/group-run.md) | 初始化、等待自检、自检、等待老化、老化、暂停和完成的切换，自检与不良判定、故障断电已实现，**只在仿真里运行，实机下发和产能记录待接入** |
| 产品 CAN 通讯内核框架 | [docs/modules/can-communication.md](../modules/can-communication.md) | 已实现内核 `CanFrame`/`CanProtocol`/`CanSignalCodec`（Intel/DBC Motorola 位域、CAN FD）、`.canproto` v1 JSON 加载器与硬件无关 `ICanBus`/`CanBusRuntime`；**复用信号、周期发送、`.dbc` 导入、ISO-TP/UDS、CAN 卡适配与产品位映射待后续接入** |
| 功能库 | [docs/modules/functions.md](../modules/functions.md) | 三种开关、启停、复位与温区设定已实现；通道的功能已定义，用于筛选可映射的模块；流程编排目录维护见[流程功能库维护指南](../modules/flow-function-maintenance.md)；**温区设定待配方使用，通道与 PLC 流程动作的运行待实现** |
| 产品监控与自适应看板 | [docs/modules/monitoring.md](../modules/monitoring.md) | 柜体胶囊滑块、按物理顺序展平的自适应看板已实现；产品格显示仿真运行中的产品状态；**读数显示与实机状态待接入** |
| 产品与产品位状态机 | [docs/modules/product-lifecycle.md](../modules/product-lifecycle.md) | 产品位与产品两套状态的流转、按配方上下限加防抖判不良（参数在设置页填写）、扫码同步与多产品位协调已实现；**实机执行层与监控界面显示待接入，防抖设置目前只用于仿真老化，不影响实际测试** |
| 产能分析 | [docs/modules/analytics.md](../modules/analytics.md) | 测试结果记录、产量与良率统计、独立 SQLite 存储、CSV/Excel 导出与侧边栏“产能分析”页已实现；**执行层未接入前没有记录写入，页面为空** |
| 日志与故障诊断 | [docs/modules/logging.md](../modules/logging.md) | Serilog 按天滚动落盘、内存最近 1000 条缓冲、`TraceBridge`、`BusStateLogger` 与日志页均已实现 |
| 黑匣子引擎 | [docs/modules/blackbox.md](../modules/blackbox.md) | 内核模型与环形窗、`BlackBoxEngine`、按天 SQLite 存储、全业务采集适配、[回放查询与 JSON/CSV 导出前端接口](../modules/blackbox-ui.md) 与侧边栏查看页均已实现 |
| 离线登录与角色分级 | [docs/modules/auth.md](../modules/auth.md) | 四级角色、内置无密码开发者账号 `Jimhppat`、本机 SQLite 多账号与 PBKDF2 密码存储、启动登录框、记住账号/密码、设置页账号管理与切换账号均已实现，参数类点位已按角色限制下发；**其他页面权限分配待后续接入** |
| 桌面端 UI 视觉规范 | [docs/ui/visual-style.md](../ui/visual-style.md) | 工业新野兽派 v2.1 已定档，全项目主窗体、页面与对话框统一遵循 |

## 4. 工程划分与技术栈

- **技术栈**：`.NET 10`、`C# 14`、`Avalonia 12`、`Material.Icons.Avalonia`、`Microsoft.Data.Sqlite` + `Dapper`、`ClosedXML`、`System.IO.Ports`、`Serilog`、`xUnit`。
- **代码目录**：
  - `src/SpiritualPivot.Kernel`：纯领域内核（拓扑、节点分组、通道、内置流程功能目录与步骤编排、老化配方、扫码、产品与产品位状态、控制组运行状态、产能记录与统计、CAN 帧/协议/信号编解码、角色账号、黑匣子模型）
  - `src/SpiritualPivot.Application`：应用编排、端口定义、认证会话、配方契约、连接管理、监控投影、产品位协调、产能记录入口与报表、CAN 总线端口与运行时、总线调度、仿真与控制组运行
  - `src/SpiritualPivot.Persistence`：项目 SQLite + `.positions.json`、本机账号库 `auth.db` 与登录缓存、`.burnin` 配方文件存储、`.canproto` 协议加载器、扫码会话 SQLite、产能记录 SQLite 与报表导出、点位表 Excel、跨进程访问锁
  - `src/SpiritualPivot.Communication`：串口与 TCP 传输适配
  - `src/SpiritualPivot.Drivers`：驱动库加载适配、`PointProbe` 读取测试、`PointAccess` 按点位表读取与下发、扫描设备
  - `src/SpiritualPivot.Functions`：功能库，程序自动执行的动作
  - `lib/DeviceLibrary`：独立驱动库的接口与加载器 DLL
  - `src/SpiritualPivot.Desktop`：Avalonia 桌面端与日志基础设施
  - `tests/SpiritualPivot.Kernel.Tests`：全层单元测试与契约回归测试
