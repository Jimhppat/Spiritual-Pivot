# 硬件接入、运行层与仿真设计

| 项 | 内容 |
|---|---|
| 状态 | 内核通道契约、驱动接口、`BusWorker`、`ChannelRuntime`、虚拟仿真与控制台启停、按 [点位的功能](connectivity.md) 启停已实现；通道与模块路号的[映射](topology.md)已可配置和保存；控制组写入 PLC、多总线装配与真实驱动待实现 |
| 日期 | 2026-12-25 |
| 技术栈 | .NET 10 / C# 14 |
| 涉及工程 | `Kernel`、`Application`、`Drivers`、`Communication`、`Desktop` |

---

## 1. 模块定位与分层红线

内核只收通道报告（`ChannelReport`）、发通道目标（`ChannelTarget`），不认识串口、地址、型号和报文。接入新设备只需新增一个驱动，内核和调度代码都不改。

| 层 | 负责 | 严禁出现 |
|---|---|---|
| `Kernel` | 收报告、算阶段、出目标 | 串口、网络、文件、设备地址、型号、异步调用 |
| `Application` | 驱动接口、通道与设备绑定、总线调度、运行层、仿真 | 寄存器、报文格式 |
| `Drivers` | 报文与物理量换算 | `ChannelId`、合格判断、重连 |
| `Communication` | 字节收发 | 设备型号 |

驱动只认“第几路（`Line`）”，内核只认 `ChannelId`，两者仅通过 `ChannelBinding(ChannelId, DeviceId, Line)` 关联。界面里的“模块”即代码里的设备。

```mermaid
flowchart LR
    Kernel["Kernel (ChannelState)"]
    Runtime["Application (ChannelRuntime 单队列)"]
    Worker["Application (BusWorker 串行轮询)"]
    Driver["Drivers (IDevice)"]
    Pipe["Communication (IBytePipe)"]

    Kernel -->|ChannelTarget| Runtime
    Runtime --> Worker
    Worker -->|LineTarget| Driver
    Driver -->|字节| Pipe
    Pipe -->|字节| Driver
    Driver -->|LineSample| Worker
    Worker -->|ChannelReport| Runtime
    Runtime --> Kernel
```

---

## 2. 内核契约与通道阶段

- **物理量（`Quantity`）**：`Voltage`（V）、`Current`（A）、`Temperature`（℃），单位固定并在驱动内换算。新增物理量只能追加在枚举末尾，不改已有数值。
- **目标与报告**：
  - `ChannelTarget`：通道期望的完整状态（输出开关 + 设定值），新目标直接取代旧目标。
  - `ChannelSample`：成功读到值（无开关量时 `OutputOn` 为 `null`，读不到的物理量不出现）。
  - `ChannelLost`：收发失败或数据过期，实际状态未知。
  - `ChannelRejected`：目标被明确拒绝，未执行。
- **通道阶段（`ChannelPhase`）**：由 `ChannelState.GetPhase(now, staleAfter, settleWithin)` 纯内存推导：
  - `Unknown`（未收到过数据） / `Idle`（关闭或无开关） / `Pending`（已下达等待回读证实） / `Running`（回读证实输出打开） / `Mismatch`（超时未一致） / `Rejected`（目标被拒） / `Lost`（失败或过期）。
  - 规则：设备应答不算生效，**必须以目标下达之后开始的回读为准**；数据过期一律按 `Lost` 处理，不沿用旧值。

---

## 3. 总线调度与运行层规则

### 3.1 驱动约束（`IDeviceDriver` / `IDevice`）
- 只使用传入的 `IBytePipe`，不自开串口、不起线程、不重连、不释放管道。
- 核对每帧应答来源与校验（站号、功能码、CRC），不符即抛异常。
- 打开输出前校验设定值，先写设定值再开输出；关闭输出不受设定值限制。
- 明确拒绝抛 `DeviceRejectedException`；超时、校验错等结果未知异常直接抛出，不私自重发。

### 3.2 总线调度（`BusWorker`）与运行层（`ChannelRuntime`）
- 每次连接创建一个 `BusWorker` 独占管道，逐台串行收发；未绑定通道的设备不轮询。
- **关闭输出优先于其他目标**；每通道只保留最新目标。
- 单台设备异常转为 `ChannelLost`，不进内核、不拖垮同总线其他设备；失败与恢复各记一条日志，失败后等待总线静默（`quiet`）并重新核对设备身份。
- 断线后未送达目标作废，重连不自动恢复输出；断线、取消或总线持续杂乱数据时 `RunAsync` 返回，由上层释放管道。
- `ChannelRuntime` 支持同时托管多条并发 `BusWorker`（一条总线一个独立 Actor，跨总线故障或阻塞互不牵连），内部按 `ChannelId` 分片为无锁单读者通道消费（最多 `Environment.ProcessorCount` 份），通道不可变快照通过 `FrozenDictionary` + `Volatile` 实现无锁 O(1) 读取；时间戳统一取自单调时钟 `SteadyClock`，不受修改系统时间影响。
- **回调与参数契约**：可选 `onSample` 事件回调会在新有效采样落盘到状态数组后直接推送给下游（如 `ProductSlotRuntime`），**可能在不同分片上并发执行，调用方必须保持非阻塞且线程安全**；多总线共用同一个 `staleAfter` 与 `settleWithin` 参数，设定值须适配最慢一条总线的单轮周期。
- **进程内开销与物理链路边界**：硬件刷新周期受串口/TCP 物理波特率与设备应答时长约束（多总线并行以 `< 1 s` 单产品刷新为**设计目标**，尚待实机驱动接入验证）。本机 Release 实测（AMD Ryzen 9 8945HX / 32 逻辑核 / Windows / `.NET 10.0.16`）：`ChannelRuntime[id]` 无锁快照读取 `p50 = 29.50 ns`、`p99 = 33.50 ns`；`ProductSlotRuntime.GetSlot` 读取 `p50 = 35.20 ns`、`p99 = 38.90 ns`；进程内 `onSample → TryEnqueueSample → Published ProductSlot` 移交 `p50 = 3.30 μs`、`p99 = 20.80 μs`。

| 时间参数 | 设定要求 |
|---|---|
| 总线读取超时 | 略大于最慢设备正常应答时间（默认 3000 ms 偏长，不应答设备每轮都会占满） |
| `quiet` | 与读取超时之和须大于设备及网关最慢应答时间（挡住迟到的应答） |
| `interval` | 两轮读取之间的停顿 |
| `staleAfter` | 大于含设备不应答时的最慢一轮时长，避免单台离线连累同总线通道误报失联 |
| `settleWithin` | 大于一轮时长加上设备输出建立时间 |

---

## 4. 独立驱动库与接入新设备

具体硬件的驱动放在独立的 DeviceLibrary 中，不进本仓库，也不引用本仓库。编写驱动按该库的 `docs/driver-spec.md`，每个驱动填写公共信息、类型表单和模块参数三张表单，其中公共信息是一个只做自我介绍的 JSON。本仓库这一侧：

- `lib/DeviceLibrary` 存放驱动库的接口和加载器两个 DLL，保证克隆后可以直接编译。驱动库的接口有变化时，用 Release 编译结果覆盖这两个文件，并重新编译所有驱动和本程序。当前接口版本为 3.0.0，主版本不同的驱动会被拒绝加载。
- `SpiritualPivot.Drivers` 是唯一引用它们的项目。[DriverLibrary](../../src/SpiritualPivot.Drivers/DriverLibrary.cs) 按目录加载驱动，把型号信息转成 `DeviceModel`，并把 `IBytePipe` 转成驱动库的通道。
- 驱动目录在“设置”中选择，默认是程序所在目录下的 `drivers`。改目录后立即生效，不断开已打开的总线。目录不变、只更新了驱动文件时，需要重启程序。
- 某个驱动加载失败时记日志并跳过，不影响其他驱动。
- 驱动以本程序的权限运行，驱动目录只放可信的文件。

目前驱动用于提供型号和[能做的功能](functions.md#7-通道的功能)、检测模块在线、扫描设备，校验 [点位表](connectivity.md)，读 PLC 的点位，以及按点位表下发。本程序没有使用模块参数。读取各路数值和控制输出还没有接入，要按[通道映射](topology.md)装配运行层，届时再把驱动库的 `IDevice` 转成本仓库的 `IDevice`。

---

## 5. 实机与仿真切换

内核、驱动接口和总线调度不感知当前是实机还是仿真，切换由 `RunModeSwitch` 替换 `ChannelRuntime` 完成，`Simulation` 用一台虚拟设备带动项目全部已保存通道：

- 每次启动默认进入**实机**，不记住上次选择；底部信息栏实机为黑底，仿真整条变为荧光黄。
- 切仿真前先释放全部硬件连接（释放失败则留在实机）；仿真期间不创建 `ConnectionManager`。
- 切回实机不自动连接、不恢复输出，仿真目标与读数不带入实机。
- 保存后若通道、控制范围或命令变化，仿真重新开始，全部虚拟输出归零关闭。切换页面不重启仿真。
- 虚拟设备按配方的电压和电流输出，取值规则见[控制组自检与老化](group-run.md#6-仿真怎么取设定值)。
- 控制台是独立窗体，见[下文](#控制台窗体)；仿真扫码目录见 [scanning.md](scanning.md)。
- 控制组的运行由 `GroupRunner` 推进，随仿真一起创建和释放。
- 功能为[“启停”](functions.md)且未指定信号的单点排在控制组前面，重名时加上模块名称。只在实机可用，不能扫码。

| 状态 | 开始 | 停止 |
|---|---|---|
| 已停止 | 可用 | 可用 |
| 已启动 | 不可用 | 可用 |
| 启动中、停止中 | 不可用 | 不可用 |
| 无数据（总线没开、读不到、不是开始或停止的值） | 不可用 | 可用 |
| 未接入设备（仿真） | 不可用 | 不可用 |

- 启停点位的状态只在控制台窗体列出它时每秒读取一次。写入失败时弹窗说明原因，不自动重发。

### 控制台窗体

入口是[产品监控](monitoring.md)页右上方的“控制台”按钮，侧边栏没有入口。点击后弹出独立窗体，标题为柜体名称，不锁定主窗体。

- **列出什么**：当前柜体的全部控制组，每组一行，有名称、状态、产品、“选择配方”、开始、停止和扫码，按钮只作用于这一行。成员跨多个柜体的组和上级组，在涉及的每个柜体都列出，操作仍作用于整组。没有成员的组不列出。
- **状态和原因**：实机且没有问题时，状态留空。范围冲突时不能开始，原因和运行故障都显示在这一行下方的红框里。
- **选择配方**：点按钮弹出列表，双击或“确定”选用，“清除配方”恢复为未选。选好后按钮显示配方名称和产品名称。打开列表时重新读取配方目录。这里只记录选了哪个配方，不核对接触器和通道映射。运行中不能换。
- **产品**：选好配方后，这一行中间按物理顺序列出本组的产品，没选配方时不显示。产品格只写状态，悬停显示物理路径，放不下时换行。
- **自检和老化**：状态、按钮和判定规则见[控制组自检与老化](group-run.md)，只在仿真时可用。实机时产品格显示“初始化”，不能开始。
- **启停点位**：归属柜体内节点或控制组的，只在对应柜体列出；其余的每个柜体都列出。
- **只开一个窗体**：在监控页切换柜体不影响已打开的窗体，再点“控制台”才换成当前柜体。正在扫码时不换。
- **同步更新**：保存项目、切换实机与仿真、重新加载驱动、保存或删除配方与流程后立即刷新，各组选过的配方保留到切换项目为止。
- **自动关闭**：切换项目或柜体被删除时关闭窗体；切换项目或实机与仿真时关闭进行中的扫码，已扫的条码保留。关闭窗体不会停止设备。

### 控制组命令解析

控制组名称显示[逻辑分区](topology.md)的完整路径。打开或保存项目时，`ControlPlanner` 根据已保存配置生成每个组的 `ControlPlan`。草稿不影响当前计划。每条命令含作用范围、点位、启动值、停止值和同一对象的独立反馈点，界面不列出命令，只显示冲突原因。

1. 汇总所选组和下级的物理成员，按物理顺序展开子树，收集节点、条码和通道。
2. 有“整组运行命令”的分支只选该命令，跳过它的下级命令和逐层电源。没有物理成员的分区不产生命令。
3. 其余范围按实际物理末端节点向上查找“测试电源使能”。同一路电源只列一次。两个上级回路重叠、遗漏回路或只选中共用回路的一部分时，显示冲突，整份命令列表置空，禁止启动。旧项目没有配置电源或当前分支命令时仍可单独仿真通道。
4. 解析不读写 PLC，也不证明实机已经启动或停止。

离线示例中，第 1 至 6 层独立电源依次绑定 `VW102` 至 `VW112`，间隔为 2。A 组从第 1、2、3 层改为第 1、3、5 层，保存后命令为 `VW102、VW106、VW110`。保留点位标识并交换第 1、2 层地址后，命令变为 `VW104、VW106、VW110`。整机单点和温区参数均不参与。

### 控制组配方绑定、PLC 接触器与源/载硬件路由解析

控制台的每个控制组各自选择测试配方（[recipes.md](recipes.md)），选择时不做校验。`.flow` 与 `.burnin` 保持硬件无关，只声明 `PLC`（`吸合 / 断开` 及接触器类型）与 `电源 / 电子负载` 功能及工作模式，绝不硬编码点位地址或模块路号；由 `ControlPlanner` 与 `GroupRecipePlanner` / `GroupHardwareResolver` 将控制组与配方编译为不可变路由表，供[产品位开始测试](product-lifecycle.md)使用，目前还没有接到界面：

1. **PLC 接触器按类型认领**：在[逻辑分区](topology.md#32-控制组与温区的点位)（控制组 → 点位）或[点位表](connectivity.md#点位归属和信号)为“启停”点位配置归属与接触器类型；`ControlPlanner` 对 `StepPlan.UsedPlcContactors()` 涉及的每种类型独立按“控制组直接绑定优先覆盖分支 → 下级控制组 → 物理子树”解析，未引用的接触器类型互不干扰。
2. **源/载能力桥接与严格硬件路由编译（`FlowCapabilities` + `GroupHardwareResolver`）**：
   - **能力提取**：`FlowCapabilities.ExtractDemands` 从流程 `ParameterSteps()` 与排程实际引用到的 `ParameterPacks` 中提取 `ChannelFunction`（`power → DcSupply`、`load → Load`）与所需 `FunctionMode`（未被引用的参数包不参与模式校验）。
   - **严格全叶覆盖（实机模式）**：实机模式下（`RequireHardwareBindings = true`），控制组内每个物理叶子节点自身或其控制组内上级节点必须覆盖所需 `ChannelFunction`（严禁越界借用组外上级通道）；所有匹配通道按物理深度优先序展开，逐路按“映射存在 → 模块/总线存在 → 驱动已加载 → 路号在上限内 → 支持通道功能 → 支持全部所需 `FunctionMode`”短路核验，模块级错误自动去重不级联。
   - **仿真边界**：仿真模式下（`RequireHardwareBindings = false`）不因缺少物理通道映射或硬件驱动阻断虚拟仿真，仍保留零通道、范围冲突与 PLC 接触器校验，并在映射与驱动齐全时尽力解析硬件路由。
3. **统一 Fail-Closed 门禁与当前边界**：任一流程、配方、接触器或硬件路由存在阻断问题时，`GroupRecipePlan` 统一清空 `ContactorBindings`、`PlcContactors` 与 `FunctionHardware`，产品位拒绝开始测试。控制台和产品监控不使用这个结果；实机 PLC 与源/载模块下发执行仍待后续运行层接入。

---

## 6. 安全边界与当前范围

- **安全边界**：断线、死机或程序退出后的输出状态由设备自身决定，软件不保证关断；涉及人身或产品安全的关断必须依赖硬件急停或设备通信超时保护。
- **断线关断确认**：`ChannelState.LastSample` 保留最近有效采样，`IsShutdownConfirmed` 在通道进入 `Lost` 后仍可区分“断线前是否已由回读证实输出关闭”。
- **当前未完成**：
  - 实机下控制组只能选配方和扫码。多总线 `ChannelRuntime` 与 `ProductSlotRuntime` 已完成并发引擎与测试，但**尚未接入实机执行层生产代码**（控制组写入 PLC、独立反馈闭环、按通道映射装配多总线运行层及真实通道驱动均待接入，实机刷新速率在接入前不会变化）。
  - 产品监控页尚未显示实时运行阶段与读数（见 [monitoring.md](monitoring.md)）。

---

## 7. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~KernelBoundaryTests|FullyQualifiedName~ChannelStateTests|FullyQualifiedName~BusWorkerTests|FullyQualifiedName~ChannelRuntimeTests|FullyQualifiedName~MultiBusChannelRuntimeTests|FullyQualifiedName~DeviceContractTests|FullyQualifiedName~LogicalTreeTests|FullyQualifiedName~PointBindingTests|FullyQualifiedName~ControlPlanTests|FullyQualifiedName~GroupRecipePlanTests|FullyQualifiedName~GroupHardwareRouteTests|FullyQualifiedName~FlowCapabilitiesTests"
```
