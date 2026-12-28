# 产品与产品位状态机设计

| 项 | 内容 |
|---|---|
| 状态 | 两套状态的流转、上下限判定、不良防抖及其设置、扫码同步与多产品位协调已实现；产品状态和防抖已用于[仿真老化](group-run.md)，**`ProductSlotBoard`、`ProductSlotRuntime` 和实机还没有接入** |
| 日期 | 2026-12-27 |
| 涉及工程 | `Kernel`（`ProductSlot`、`TestLimitSet`、`FailDebouncePolicy`）、`Application`（`ProductSlotBoard`、`ProductSlotRuntime`）、`Desktop`（设置页） |

---

## 1. 为什么分两套

产品位是工位，产品是装在上面的东西，两者的状态不是一回事：产品可以已经判了不良，而工位还在通电测试。

| 产品位状态 | 含义 |
|---|---|
| `Idle` 空闲 | 空位，等待扫齐条码 |
| `Standby` 待机 | 产品已识别，等待开始测试 |
| `Testing` 测试中 | 测试没有结束，产品可能已经不良 |
| `Completed` 已完成 | 测试已结束，等待取下 |
| `Fault` 故障 | 已确认的设备故障，要人工恢复 |

| 产品状态 | 含义 |
|---|---|
| `Pending` 待测 | 已装入，还没开始 |
| `Testing` 测试中 | 正在测，超限还没达到防抖次数 |
| `Pass` 合格 | 配方跑完，有有效测量且没有判不良 |
| `Fail` 不良 | 超限达到防抖次数，不可撤销 |
| `Aborted` 中止 | 测试结束了，但没有质量结论 |

产品位状态不单独存，按下面的顺序推导，先满足的先算：

1. 有故障 → `Fault`
2. 没有产品 → `Idle`
3. 没有开始时间 → `Standby`
4. 没有结束时间 → `Testing`
5. 其余 → `Completed`

---

## 2. 流转

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Standby : 扫齐条码
    Standby --> Idle : 清空或没扫齐
    Standby --> Testing : 开始测试
    Testing --> Testing : 产品判不良
    Testing --> Completed : 测试结束
    Completed --> Idle : 取下
    Idle --> Fault : 确认故障
    Standby --> Fault : 确认故障
    Testing --> Fault : 结束测试
    Completed --> Fault : 保留结论
    Fault --> Idle : 恢复空位
    Fault --> Standby : 恢复待测产品
    Fault --> Completed : 恢复已结束产品
```

- **判不良不等于测试结束**：超限达到防抖次数时记为 `Fail`，保留达到次数那一刻的读数作证据，产品位仍是 `Testing`，不能取下。之后的读数不再判定。
- **结束方式不改结论**：完成、中止、故障都会记下结束时间，已经是 `Fail` 的保持 `Fail`。
- **每次测试有自己的标识**：`RunId` 在开始测试时生成，之前为空，到取下为止不变，复测会换新的。产能记录用它防止重复。
- **没测到就不算合格**：配方跑完但没有一次读数和上下限比较过，记为 `Aborted`，不记 `Pass`。
- **故障结束测试**：没有不良的记为 `Aborted`。故障期间只能恢复，不能再完成、中止或取下。重复上报保留第一次的原因和时间。
- 不允许的操作抛 `InvalidOperationException`，状态不变。时间早于上一次变更时拒绝。

---

## 3. 上下限判定（`TestLimitSet`）

- 上下限取自配方参数包中该步骤的 `voltageMin`、`voltageMax`、`currentMin`、`currentMax`，见 [配方设计](recipes.md)。设定值和限流不参与判定。
- 只填一边也可以，等于边界算合格。
- 上电步骤的范围只判 `DcSupply` 通道，拉载步骤的只判 `Load` 通道，用错直接报错。
- 不算测量的情况：输出已关闭、没有对应的读数、该物理量没填范围、步骤没填参数。没有输出开关的通道（`OutputOn` 为 `null`）照常判定。
- 要比较的读数里有 `NaN` 或无穷大时，整次采样作废，原状态不变。
- 单次超限只是一条读数，是否判不良由下面的防抖决定。

---

## 4. 不良防抖（`FailDebouncePolicy`）

在“设置 → 项目”里填写，保存在本机 `settings.json`：

| 参数 | 默认 | 范围 |
|---|---:|---:|
| 连续不良时间 | 5 秒 | 1–3600 整数秒 |
| 连续不良次数 | 3 次 | 1–100 次 |

**连续超限跑满一次“连续不良时间”，记 1 次；同一通道记满“连续不良次数”，产品判不良。** 只出现一次超限读数永远不会判不良。

- 每个通道各记各的时间和次数，互不相加。产品的进度取次数最多的那个通道。
- 恢复合格时，没跑满的这一轮清零，**已经跑满的次数保留，在整次测试里累加**。
- 输出关闭时，没跑满的这一轮清零，已跑满的次数保留。断电的时间不算不良时间。
- 缺少读数或没填上下限时，这一轮继续保留，但不会因此记次数。
- 只按采样时间计算。两次采样隔得再久，一次也只记 1 次，多出的时间不要。
- 同一通道时间相同或更早的读数忽略。
- 参数在开始测试时取定，中途改设置只影响之后开始的测试。换产品从零开始。

例一：两个通道都一直超限，默认参数。

| 时间 | 电源次数 | 负载次数 | 产品 |
|---|---:|---:|---|
| 0 秒 | 0 | 0 | 测试中 |
| 5 秒 | 1 | 1 | 测试中 |
| 10 秒 | 2 | 2 | 测试中 |
| 15 秒 | 先到的通道记满 3 次 | — | 不良 |

例二：断续超限，默认参数。

| 时间 | 读数 | 已跑满次数 |
|---|---|---:|
| 0 秒 | 超限 | 0 |
| 5 秒 | 超限 | 1 |
| 6 秒 | 合格 | 1 |
| 20 秒 | 超限 | 1 |
| 25 秒 | 超限 | 2 |
| 30 秒 | 超限 | 3，判不良 |

例三：时间 5 秒、次数 1 次。0 秒超限，2 秒关闭输出，这一轮清零。602 秒恢复后又超限，重新计时，到 607 秒仍超限才判不良。

---

## 5. 多产品位协调（`ProductSlotBoard` 与 `ProductSlotRuntime`）

项目提供两套共享同一状态机语义的产品位协调器，按调用方式二选一：

- **`ProductSlotRuntime`（实时并发执行首选）**：按 `ProductPosition` 静态分片（最多 `Environment.ProcessorCount` 个无锁单读者邮箱），同一产品位的采样判定与生命周期命令严格串行、跨产品位并发推进。读路径（`GetSlot`、`TryGetChannelFunction`）通过 `FrozenDictionary` + `Volatile` 无锁 O(1) 返回不可变快照；写路径中采样经 `TryEnqueueSample` 零阻塞推入分片，生命周期命令（`SyncScanAsync`、`StartTestAsync`、`CompleteTestAsync`、`AbortTestAsync`、`UnloadAsync`、`ReportFaultAsync`、`ClearFaultAsync`）均**在分片执行时盖时间戳**，避免并发采样早于命令入队导致时间回退误拒。`onChanged` 仅在发生可观测状态变化时触发，**可能在不同分片上并发执行，订阅方不得阻塞**。
- **`ProductSlotBoard`（串行调用方使用）**：不加锁、同步 API，适合单线程离线仿真、回放或串行脚本场景。

两者共同规则：通道只影响它直属的产品位，柜体、层上的公共通道不参与判定（`ProductSlotRuntime.TryEnqueueSample` 对非直属通道直接返回 `false`）。

### 5.1 扫码同步

在条码**落盘成功之后**调用 `SyncScan`：

| 当前 | 扫码结果 | 处理 |
|---|---|---|
| 空闲 | 没扫齐 | 保持空闲 |
| 空闲 | 扫齐 | 装入产品，进入待机 |
| 待机 | 清空或没扫齐 | 移除产品，回到空闲 |
| 待机 | 条码相同 | 不变 |
| 待机 | 扫齐了另一件 | 换成新产品 |
| 测试中、已完成、故障 | 任意 | 不变 |

取下产品和解除故障不会自动重新装入旧条码，有新扫码时由调用方再次同步。没有配置条码的产品位始终空闲。

---

## 6. 接入执行层时的约定

- **防抖设置要传进来**：实时并发执行层通过 `ProductSlotRuntime` 调用 `await runtime.StartTestAsync(nodeId, plan, settings.DebouncePolicy)`（串行调用方使用 `board.StartTest(...)`）。现在程序里还没有生产代码调用它们。设置的防抖参数目前只用于[仿真老化](group-run.md)，在开始老化时取定。
- **选对测量时段**：上电爬升等阶段不该判定的读数，由执行层决定不送进来。
- **确认故障**：一次收发失败就会报 `ChannelLost`，不能直接当故障。何时算故障由执行层决定，再调用 `ReportFaultAsync`（或串行 `ReportFault`）。
- **不下发命令**：判不良只改状态，不会关输出。`Completed` 只表示测试结束，是否已断电以设备回读为准，取下前的安全检查由执行层负责。
- **时间来源**：采样时间取自 `SteadyClock`；`ProductSlotRuntime` 的异步生命周期命令在分片执行时由 `SteadyClock`（或注入的线程安全时钟）自动盖时间戳，串行调用 `ProductSlotBoard` 时传入的时间也要用 `SteadyClock`。
- **记录产能**：开始测试后取定归属信息，结束后、取下前读取 `runtime.GetSlot(nodeId)` 写入并调用 `await runtime.UnloadAsync(nodeId)`，步骤见 [产能分析](analytics.md)。
- **重启即清空**：状态和防抖进度只在内存里。程序重启后全部为空位，历史扫码不能恢复之前的结论，也不会续测。

监控界面显示和自动排程还没有做。产能记录的存储已经有了，等执行层调用。

---

## 7. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~ProductSlot|FullyQualifiedName~TestLimitSet|FullyQualifiedName~FailDebounce|FullyQualifiedName~DebounceSettings"
```
