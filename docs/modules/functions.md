# 功能库设计

| 项 | 内容 |
|---|---|
| 状态 | 启停已接到点位表和控制台；复位已接到顶部控制栏，只用虚拟 PLC 试过；温区设定已完成，还没有使用，手动设温用参数设定页的下发；定时重复写的开关已完成，还没有使用；通道的功能已定义，用于通道映射，还不能运行 |
| 日期 | 2026-12-26 |
| 涉及工程 | `Functions`；通道的功能在 `Kernel` 和 `Drivers` |

---

## 1. 放什么

`SpiritualPivot.Functions` 存放程序自动执行的动作。配方流程编辑器里的只读积木目录由内核 [FlowFunctions](steps.md) 统一定义（新增与维护流程功能见[流程功能库维护指南](flow-function-maintenance.md)），后续执行层对接时从这里取用动作实现。

| 是什么 | 放在哪里 |
|---|---|
| 设备怎么通信 | 独立驱动库 |
| 用哪个点位，写什么值 | 项目配置：[点位表](connectivity.md) 中点位的功能 |
| 按什么顺序做，怎么算成功 | 功能库 |
| 怎么显示和操作 | `Desktop` |

- 要程序自动执行，并且有顺序、定时或判断的动作，才放进来。只是手动写一个值的，用点位表的“下发”或“参数设定”页，见[参数类点位](connectivity.md#参数类点位)。
- 急停、脱扣、超温断电等安全保护由 PLC 程序完成，不放进来。

## 2. 规则

- 只依赖 `Application` 和 `Kernel`，不引用驱动、通信、存储和界面，由 `FunctionBoundaryTests` 检查。
- 读写点位统一用 `IPointAccess`，代码里不出现点位地址、从站号和 PLC 型号。
- 一个动作一个类，不按模块或点位建。功能可以使用开关，但功能之间不互相调用，先后顺序由调用方安排。
- 通道状态用内核已有的 `ChannelState`，不另存一份。

## 3. 开关

一个对象对应一个点位。三种开关用法相同，调用方只认父类 `PointSwitch`，创建时选其中一种。怎么写由各自的 `ApplyAsync` 决定：

| 类 | 适合的点位 |
|---|---|
| `LatchingSwitch` | 写一次就保持 |
| `KeepAliveSwitch` | 要定时重复写才保持，PLC 收不到会自己关闭 |
| `PulseSwitch` | 只要一个短信号，写 ON 后必须写回 OFF |

### 3.1 共同能力（`PointSwitch`）

| 成员 | 作用 |
|---|---|
| `Options` | 可以选的内容，来自点位表，有几个都行；没有点表的“位”按 ON、OFF |
| `SetAsync` | 切换到一个选项，写入后读回核对 |
| `WatchAsync` | 每秒读一次，直到取消；断线后继续尝试，恢复后自动更新 |
| `Current` | PLC 中的当前选项 |
| `Changed` | `Current` 变化时通知，可能不在界面线程 |
| `DisposeAsync` | 不再下发，也不改变 PLC 中的值 |

- 读不到、值不在选项里、停止读取，或写入后没有核对成功时，`Current` 为空，表示不确定。
- 命令没有发出去时抛出 `InvalidOperationException`，`Current` 不变。上一次切换还没完成时，再切换也会被拒绝。
- 写入前或写入中开始的读取不采用，避免显示旧值。
- `Current` 只说明点位的值，不证明设备真的动作了。

### 3.2 定时重复写（`KeepAliveSwitch`）

创建时给出关闭用的选项、重复间隔和失联时限，时限应不大于 PLC 的超时时间。

- 切换并核对成功后开始重复。选关闭用的选项时，先停止重复，再写一次。
- 每次重复前先读一次。值已被 PLC 或别处改掉时停止重复，不写回去。
- 短暂失败会继续尝试。超过失联时限没有写成功就停止，通讯恢复后也不会接着写，要重新切换。这样设备不会在没人操作时自己启动。
- 关闭失败时重复也已停止，由 PLC 超时后自己关闭。

### 3.3 短信号（`PulseSwitch`）

创建时给出 ON 和 OFF 两个选项，以及保持时间，默认 0.5 秒。

- 切换到 ON 时依次执行：先读一次，写 ON 并读回确认，保持一段时间，写 OFF 并读回确认。两次都确认才算成功。
- 开始前已经停在 ON 的，先写 OFF，让 PLC 能看到从 OFF 到 ON 的变化。读不到就不下发。
- ON 不自动重发。没有应答或没有确认时，照样写 OFF；没有发出去或被 PLC 拒绝时没有写进去，不再写 OFF。
- OFF 最多试 3 次，都不成功时说明信号可能还停在 ON。
- 途中释放时等 OFF 写完才结束。

### 3.4 不适合的点位

写入后 PLC 马上自己清零的点位，读回不是写入的值，会当成没有确认；直接填数值的设定值。

## 4. 启停（`StartStop`）

开始和停止各写一个选项。写什么由启停决定，怎么保持由里面的开关决定，目前用 `LatchingSwitch`。

- 控制台只为“启停”且未指定信号的点位创建单点 `StartStop`。测试电源使能、整组运行命令进入[控制组预览](device-access.md#控制组离线预览)。两条路径都按[点位表](connectivity.md)取开关量 ON、OFF 对应的触发值，自定义点表用参数 1 和 0。
- `StartAsync` 和 `StopAsync` 各写一次，规则同 `SetAsync`。
- `IsStarted` 按点位的值得出，读不到或是其他选项时为空。
- 一个对象只管一个点位，不含多个点位的先后顺序、延时和联锁。

控制台怎么显示见 [硬件接入](device-access.md)。

## 5. 温区设定（`ZoneTemperature`）

把实际温度写入一个点位，用哪个点位由调用方给出。点位须是读写的 16 位整数，不能配置点表。点位表中没有对应的功能，不读取点位所属的[温区](topology.md)。

- `SetAsync` 按倍数换算后写一次并读回核对，不自动重发，也不保存设定值。例如倍数 0.1，设定 85 写入 850。
- 倍数表示不了的温度直接拒绝，不取近似值。例如倍数 10 时不能设定 85。
- 范围只检查数据类型能存的大小。允许的最高温度和超温保护由 PLC 程序负责。

## 6. 复位（`Reset`）

用功能为“复位信号”的点位创建，每次 `RunAsync` 复位一次，由里面的 `PulseSwitch` 写 ON 再写 OFF。

- 点表须有 OFF：[开关量](connectivity.md)，没有点表的“位”，或自定义点表同时有参数 1（当作 ON）和 0（当作 OFF）。只有参数 1 的不能复位。
- 成功只表示 ON 和 OFF 都已读回确认，不证明故障已经消除。复位后设备会不会自己启动由 PLC 程序决定。

### 6.1 控制栏的“复位”

- 按钮在“开机”左边，每个页面都能点。仿真时，或已保存的项目中没有复位点位时为灰色。
- 只有一个复位点位时，点按钮直接复位。有多个时在按钮下方展开列表，点哪一行就复位哪一个，列表不收起。两种都不再确认。
- 列表显示点位名称，重名时加上模块名称，右边是最近一次的结果和时间。点表没有 OFF 的变灰。
- 按钮在执行时显示“复位中”，成功后显示“已复位”2 秒。失败时在窗口上方提示原因，之后悬停在那一行上也能看到，只有一个点位时悬停在按钮上。
- 收起列表不影响正在进行的复位。关机、断开总线、切到仿真、换项目和退出程序都先等 OFF 写完。
- 所有账号都可以复位。每次操作记入黑匣子。

## 7. 通道的功能

通道只说明要做什么，由[通道映射](topology.md#34-通道映射channelbinding)决定用哪个模块。换模块时通道不用改。

| 功能 | 模式 | 能做的模块类型 |
|---|---|---|
| 直流供电 | 恒压输出 | 电源、双向源载 |
| 拉载 | 恒流、恒压、恒功率、恒阻、LED | 负载（没有 LED）、双向源载 |
| 电池充电 | 恒流、先恒流后恒压 | 双向源载 |
| 电池放电 | 恒流 | 双向源载 |

- 定义在 [ChannelFunctions](../../src/SpiritualPivot.Kernel/Channels/ChannelFunctions.cs)，不出现型号、地址和报文。
- 模块能做哪些模式，由 [FunctionModes](../../src/SpiritualPivot.Drivers/FunctionModes.cs) 按模块类型从驱动的类型表单换算。增加同类型的型号只写驱动，不改这里。具体某个型号只有驱动声明了的模式才算支持。
- 双向源载的快速和慢速恒流只是上升速度不同，算同一种模式。
- 控温和开关由 PLC 点位完成，仍在[点位表](connectivity.md)中选功能。
- 目前没有定义各模式的设定参数，也不下发。
- 通道功能与配方流程已通过 `Kernel` 的 [FlowCapabilities](../../src/SpiritualPivot.Kernel/Steps/FlowCapabilities.cs) 打通能力桥接，将 `FlowFunctions` 与排程引用的负载模式映射到 `ChannelFunction` / `FunctionMode`，用于控制台离线硬件路由编译与就绪门禁（见 [device-access.md](device-access.md)）；实机参数下发与运行层执行仍待后续接入。

## 8. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~FunctionBoundaryTests|FullyQualifiedName~SwitchTests|FullyQualifiedName~StartStopTests|FullyQualifiedName~ResetTests|FullyQualifiedName~ZoneTemperatureTests|FullyQualifiedName~PointFunctionTests|FullyQualifiedName~PointWriterTests|FullyQualifiedName~ChannelFunctionTests"
```
