# 硬件接入约定

内核只接收通道报告、发出通道目标，不知道串口、地址、型号和报文。接入一种新设备只需新增一个驱动，内核和调度代码都不改。

## 分层

| 层 | 负责 | 不能出现 |
|---|---|---|
| Kernel | 收报告、算状态、出目标 | 串口、网络、文件、设备地址、型号、异步调用 |
| Application | 驱动接口、通道与设备的绑定、总线调度 | 寄存器、报文格式 |
| Drivers | 把报文换算成物理量 | `ChannelId`、合格判断、重连 |
| Communication | 收发字节 | 设备型号 |

依赖方向是 Drivers → Application → Kernel。`SpiritualPivot.Drivers` 项目在接入第一台真实设备时建立，只引用 Application。

驱动只认“第几路”，内核只认 `ChannelId`，两者只在 `ChannelBinding(ChannelId, DeviceId, Line)` 里对应。

## 数据怎么走

```text
内核 ── ChannelTarget ─→ BusWorker ── LineTarget ─→ IDevice ── 字节 ─→ 设备
内核 ←─ ChannelReport ── BusWorker ←─ LineSample ── IDevice ←─ 字节 ── 设备
```

| 内核类型 | 含义 |
|---|---|
| `ChannelTarget` | 通道应处于的完整状态：输出开关和设定值。新目标直接取代旧目标 |
| `ChannelSample` | 读到了值 |
| `ChannelLost` | 没有拿到数据，实际状态未知 |
| `ChannelRejected` | 目标被明确拒绝，没有执行 |

内核类型见 [ChannelContract](../../src/SpiritualPivot.Kernel/Channels/ChannelContract.cs)。[ChannelState](../../src/SpiritualPivot.Kernel/Channels/ChannelState.cs) 保存一个通道的目标和最近报告，据此算出运行、等待、不一致、被拒绝或失联。驱动接口见 [DeviceContracts](../../src/SpiritualPivot.Application/Devices/DeviceContracts.cs)，调度见 [BusWorker](../../src/SpiritualPivot.Application/Devices/BusWorker.cs)。

物理量目前有电压、电流和温度，单位固定为 V、A、℃。新增种类时在 `Quantity` 末尾追加，已有数值不改。

## 接入一种新设备

1. 实现 `IDeviceDriver` 和 `IDevice`。可参照 [DemoPsuDriver](../../tests/SpiritualPivot.Kernel.Tests/DemoPsuDriver.cs)，它是测试用的虚构两路电源，走 Modbus RTU。
2. 照 [DeviceContractTests](../../tests/SpiritualPivot.Kernel.Tests/DeviceContractTests.cs) 写虚拟设备测试，至少覆盖碎片应答、不应答、迟到应答、设备拒绝和断线重连。
3. 把驱动加入装配处的驱动列表。
4. 用真实设备核对：每个物理量的单位和量程、最慢应答时间，以及拔线、断电、重新上电后的输出状态。

厂商只提供 DLL 的设备不经过 `IBytePipe`。`IDevice` 和内核类型不变，`AttachAsync` 需要另加入口，接入时再定。

## 规则

### 驱动

- 只使用传入的管道。不自己开串口、起线程或重连，也不释放管道。
- 单位在驱动内换算好。读不到的路或物理量不返回，不能用 0 或旧值顶替。
- 核对每个应答的来源和校验，例如站号、功能码和 CRC，不符就抛出异常。
- 打开输出时，缺少、不支持或超出范围的设定值在发送前拒绝，然后先写设定值，再开输出。关闭输出不受设定值影响。
- 明确拒绝时抛出 `DeviceRejectedException`。超时、校验失败等其他异常表示结果未知，直接抛出，不重发。

### 调度

- 每次连接创建一个 `BusWorker`，由它独占管道，逐台串行收发。没有绑定通道的设备不轮询。
- 关闭输出优先于其他目标。每个通道只保留最新目标。
- 驱动异常转成 `ChannelLost`，不传进内核，也不影响同一总线上的其他设备。设备变为失败和恢复时各记一条日志。
- 收发失败后，等总线静默再继续，并重新核对设备身份。
- 断线后未送达的目标作废，重连后不自动恢复输出。
- 断线、取消或总线持续有杂乱数据时，`RunAsync` 会返回。此后由取得管道的一方释放管道，需要继续时重新连接。

### 内核

- 设备应答不算生效，以目标下达之后开始的读数为准。
- 数据过期按失联处理，不沿用旧值。
- 失败后是否重新下发、设定值是否到位，由业务规则决定。

## 装配

所有总线的报告进入同一个队列，由一个消费者依次交给内核，内核因此不需要加锁。目标和判断的时刻都取自 [SteadyClock](../../src/SpiritualPivot.Application/Devices/SteadyClock.cs)，修改系统时间不会打乱先后。

```csharp
// 每条已连接的总线
await using var pipe = manager.Acquire(bus.Id);
var worker = new BusWorker(pipe, devices, bindings, drivers, report => queue.Writer.TryWrite(report),
    interval: TimeSpan.FromMilliseconds(200), quiet: TimeSpan.FromMilliseconds(100));
await worker.RunAsync(cancellationToken);

// 消费者收到报告
state = state.Apply(report);
var phase = state.GetPhase(SteadyClock.UtcNow, staleAfter, settleWithin);

// 消费者下达目标，先记录再下发
state = state.Request(target, SteadyClock.UtcNow);
worker.Submit(target);
```

| 时间参数 | 要求 |
|---|---|
| 总线的读取超时 | 略大于最慢设备的正常应答时间。默认 3000 ms 偏长，不应答的设备每轮都会占用这么久 |
| `quiet` | 与读取超时相加，须大于设备和网关最慢的应答时间。Modbus RTU 应答不带序号，同一台设备的迟到应答只能靠它挡住 |
| `interval` | 两轮读取之间的停顿 |
| `staleAfter` | 大于最慢一轮的时长，要算上有设备不应答的情况，否则一台离线会让同一总线的其他通道误报失联 |
| `settleWithin` | 大于一轮的时长加上设备输出的建立时间 |

关闭指令要等正在进行的一次收发结束。这次收发若恰好失败，还要等完读取超时和静默时间。

## 安全边界

断线、死机或程序退出后，输出保持什么状态由设备决定，软件无法保证关闭。涉及人身或产品安全的关断必须依靠硬件，例如急停回路或设备自带的通信超时保护。

## 当前范围

已有内核类型、驱动接口、总线调度和虚拟设备测试。尚无设备与绑定的保存和编辑界面、桌面端装配以及真实设备驱动。控制台页面仍是本地模拟，不会向硬件下发。

## 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~KernelBoundaryTests|FullyQualifiedName~ChannelStateTests|FullyQualifiedName~BusWorkerTests|FullyQualifiedName~DeviceContractTests"
```

[KernelBoundaryTests](../../tests/SpiritualPivot.Kernel.Tests/KernelBoundaryTests.cs) 检查内核的编译结果。内核一旦引用其他项目、厂商 SDK、文件、网络、线程或本机 DLL，测试就会失败。虚拟设备测试经本机 TCP 走真实连接。串口和真实设备需要另行验证。
