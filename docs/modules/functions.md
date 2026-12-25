# 功能库设计

| 项 | 内容 |
|---|---|
| 状态 | 启停已接到点位表和控制台；温区设定已完成，还没有使用，手动设温用参数设定页的下发；定时重复写的开关已完成，还没有使用 |
| 日期 | 2026-12-24 |
| 涉及工程 | `Functions` |

---

## 1. 放什么

`SpiritualPivot.Functions` 存放程序自动执行的动作。界面和配方需要时从这里取用，不各写一遍。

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

一个对象对应一个点位。两种开关用法相同，调用方只认父类 `PointSwitch`，创建时选其中一种：

| 类 | 适合的点位 |
|---|---|
| `LatchingSwitch` | 写一次就保持 |
| `KeepAliveSwitch` | 要定时重复写才保持，PLC 收不到会自己关闭 |

### 3.1 共同能力（`PointSwitch`）

| 成员 | 作用 |
|---|---|
| `Options` | 可以选的内容，来自点位表，有几个都行；没有点表的开关量按 ON、OFF |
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

### 3.3 不适合的点位

写入后 PLC 会自己清零的点位、直接填数值的设定值。

## 4. 启停（`StartStop`）

开始和停止各写一个选项。写什么由启停决定，怎么保持由里面的开关决定，目前用 `LatchingSwitch`。

- `StartStop.Open` 用功能为“启停”的点位创建。功能在[点位表](connectivity.md)中分配，参数 1 是开始，0 是停止。
- `StartAsync` 和 `StopAsync` 各写一次，规则同 `SetAsync`。
- `IsStarted` 按点位的值得出，读不到或是其他选项时为空。
- 一个对象只管一个点位，不含多个点位的先后顺序、延时和联锁。

控制台怎么显示见 [硬件接入](device-access.md)。

## 5. 温区设定（`ZoneTemperature`）

把实际温度写入一个点位，用哪个点位由调用方给出。点位须是读写的 16 位整数，不能配置点表。点位表中没有对应的功能，不读取点位所属的[温区](topology.md)。

- `SetAsync` 按倍数换算后写一次并读回核对，不自动重发，也不保存设定值。例如倍数 0.1，设定 85 写入 850。
- 倍数表示不了的温度直接拒绝，不取近似值。例如倍数 10 时不能设定 85。
- 范围只检查数据类型能存的大小。允许的最高温度和超温保护由 PLC 程序负责。

## 6. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~FunctionBoundaryTests|FullyQualifiedName~SwitchTests|FullyQualifiedName~StartStopTests|FullyQualifiedName~ZoneTemperatureTests|FullyQualifiedName~PointFunctionTests|FullyQualifiedName~PointWriterTests"
```
