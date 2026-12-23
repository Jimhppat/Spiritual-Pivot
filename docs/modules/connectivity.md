# 项目总线、模块与连接管理设计

| 项 | 内容 |
|---|---|
| 状态 | 串口/TCP 总线与模块配置、持久化、单会话独占管道、一键连接/断开服务（`IBusCommunicationService`）、`PointProbe` 读取测试与 控制栏 [开机、关机与总线状态](connectivity-ui.md)、模块应答延迟监测均已就绪；待真机实测 |
| 日期 | 2026-12-23 |
| 技术栈 | .NET 10 / C# 14 / `System.IO.Ports` / TCP / SQLite |
| 涉及工程 | `Application`、`Communication`、`Drivers`、`Persistence`、`Desktop` |

---

## 1. 模块定位与边界

这个模块管理项目里的**物理总线（串口 / TCP）**、**挂在总线上的硬件模块**以及**连接生命周期与字节读写管道**。

- **管什么**：总线参数配置与保存、手动连接/断开、打开前串口存在性检查、单连接独占读写管道（`IBytePipe`）、总线上的模块列表管理、PLC 点位只读测试、扫描设备、已打开总线的应答延迟监测。
- **不管什么**：后台自动重连、设备业务轮询和输出控制（业务轮询归 [硬件接入、运行层与仿真](device-access.md)）。

```mermaid
flowchart LR
    UI["Desktop (连接管理页 / 读取测试弹窗)"]
    Probe["Drivers (PointProbe / DriverLibrary)"]
    Mgr["Application (ConnectionManager / BusDefinition / DeviceDefinition)"]
    Transport["Communication (TransportFactory: 串口 / TCP)"]
    Store["Persistence (ConnectionBuses / ConnectionDevices)"]

    UI --> Mgr
    UI --> Probe
    Probe -->|IBytePipe| Mgr
    Mgr -->|ITransportFactory| Transport
    UI -->|经 TopologyEditor 保存| Store
```

---

## 2. 总线配置与状态

一条总线（`BusDefinition`）在项目中独立保存，不绑定特定物理节点或 `ChannelTwin`。

| 传输方式 | 默认参数 | 说明 |
|---|---|---|
| 串口 | `9600`、`8N1`、无流控 | 端口手动填写；数据位 5–8；校验无/奇/偶；停止位 1/2；流控支持 XON/XOFF、RTS/CTS |
| TCP | 无默认地址或端口 | 软件主动连接远端 IP，端口 `1..65535` |
| 超时 | 连接 5000 / 读取 3000 / 写入 3000 ms | 按总线配置，作用于单次底层操作 |

- 配置通过 `TopologyEditor` 编辑，与拓扑、通道、控制组共用保存与放弃流程；**草稿有未保存参数改动时禁止连接**。
- 在线时允许改名；修改端点、超时或删除总线前必须先断开。
- 仿真模式下停用 `ConnectionManager`，界面显示“仿真时停用”（详见 [device-access.md](device-access.md)）。

---

## 3. 总线上的模块（`DeviceDefinition`）

在“连接管理”页左侧选中总线，右侧管理挂在该总线上的模块。型号来自独立驱动库，见 [硬件接入](device-access.md)。能否共用总线由型号决定：

| 型号类型 | 从站号 | 单总线数量限制 |
|---|---|---|
| 有从站号（`MaxStation != null`） | 必填，`1..MaxStation`，同总线不可重复 | 多个；支持一次批量新增连续从站号 |
| 无从站号（`MaxStation == null`） | 不填 | 仅 1 个，独占总线 |

- 没有加载到驱动的模块显示“缺少驱动”和型号标识。项目照常打开和保存，模块可以改名、换型号或删除，但不测延迟，也不能做读取测试。
- 没有可用驱动时不能新增模块，提示到“设置”中选择驱动目录。
- 批量新增时在名称后自动拼接从站号（如“电源-02”）；任一从站号或名称冲突则整批拒绝。
- 模块名称在同一总线内唯一；删除总线时连同挂在上面的模块一并删除。
- “串口已打开”或“TCP 已连接”不代表模块在线有应答，需通过下方的应答延迟或读取测试确认。

---

## 4. 读取测试（`PointProbe`）

选中 PLC 模块后点“读取测试”，通过驱动读一次点位，用来核对接线、串口参数与从站号（只读不写，不要求 PLC 运行专用程序）：

- 型号：已加载驱动的 PLC。电源、负载等没有点位的模块不可用。
- 范围：可选的点位区由驱动决定，Easy302 为 `D0..D7999` 和 `M0..M7999`，单次最多 `125` 个。
- 行为：总线参数须先保存；未连接时临时打开读完关闭，已连接时与延迟监测轮流使用同一条连接，不断开；总线正被占用或处于仿真时不可测试；关闭窗口立即取消等待。
- 结果：字点位显示有符号 16 位值与十六进制原值，位点位显示 ON 或 OFF，原始收发字节自动记入“连接”日志。

| 结果提示 | 排查方向 |
|---|---|
| 已应答 | 线路已通，与 PLC 编程软件核对数值，确认点位地址也对 |
| 没有应答 | 未收到任何字节：检查接线、从站号、PLC 是否处于 RUN、串口是否设为 Modbus-RTU 从站 |
| 收到了数据，但不是有效的应答 | 有信号但帧不对：检查波特率、数据位、校验和停止位 |
| 有应答，但拒绝读取这个地址 | 线路已通，更换点位重试 |
| 总线已断开 | 读取途中总线被关闭，重新读取即可 |

---

### 扫描设备

选中总线后点“扫描设备”，逐个从站号用已加载的驱动识别，只读不写。列出有应答的从站，勾选后加入项目草稿，保存项目后生效。

| 显示 | 含义 |
|---|---|
| 型号，已勾选 | 驱动核实了型号 |
| 型号待确认 | 应答符合协议，但型号无法核实，需要人工勾选。多个驱动都符合时可以选择型号 |
| 未知设备 | 有应答，但没有驱动认识它，不能加入 |
| 应答无效 | 有数据但无法解析。检查波特率和校验位，或加长等待时间 |
| 已在项目中 | 该从站号已有模块，不能重复加入 |

- 总线参数须先保存。总线正在连接、被占用、处于仿真或已挂独占模块时不可扫描，没有驱动时提示选择驱动目录。
- 默认扫描全部从站号，每个等待 200 ms，全部没有应答时约需 1 分钟。应答慢的设备要加长等待，否则迟到的应答可能算到下一个从站号上。
- 总线未打开时临时打开，扫完关闭。已打开时与延迟监测轮流使用同一条连接，扫描期间暂停测延迟，不断开总线。
- 可随时停止，已找到的结果保留。关闭窗口也会停止。
- 加入的模块以“型号-从站号”命名。每次扫描的范围和结果记入“连接”日志。

### 应答延迟（`BusLatencyMonitor`）

总线打开后，每 2 秒依次用驱动的只读识别询问挂在上面的已保存模块，从发出请求到收到完整应答的时间就是延迟。Easy302 的识别是读一次 D0。

- 开机和在连接管理页单独连接都会开始测量，断开即停止。没有挂模块，或模块都缺少驱动的总线不发送任何报文，只定时接收并丢弃数据，用来发现对端断开或转换器拔出。
- 模块拒绝识别请求也算有应答。超时、应答无效，或驱动确认不是该型号，都算无应答，总线保持打开，其他模块继续测量。等待时间由总线的读取超时决定。
- 本次连接中应答过的模块不再应答算断线，从未应答算超时，恢复应答后重新显示延迟。网线被拔出时 TCP 不会立即报错，靠模块不再应答发现。
- 失败后先等总线静默 100 ms 并丢弃迟到数据，避免把上一次的应答算进下一次。
- 每台模块变为无应答和恢复时各记一条日志，不会每轮重复。
- 监测期间由它占用管道。读取测试和扫描设备通过 `RunExclusiveAsync` 与它轮流收发。将来接入 `BusWorker` 时管道改由 `BusWorker` 占用，延迟也应由它提供，两者不能同时占用一条总线。

---

## 5. 管道契约、故障与日志

```csharp
await using var manager = new ConnectionManager(new TransportFactory(), project.GetBuses());
var result = await manager.TryConnectAsync(busId, cancellationToken);
if (!result.Success) return;
await using var pipe = manager.Acquire(busId);
int received = await pipe.ReadAsync(buffer, cancellationToken);
```

- **打开前预检查**：Windows 串口适配器先查询系统现有 COM 口；目标串口不存在时直接返回 `PortNotFound` 并列出可用串口，不调用 `SerialPort.Open()`。
- **单会话独占**：一次连接只授予一个 `IBytePipe`；允许同时进行 1 次读和 1 次写，多个写请求串行排队，重复获取管道或并发读会被拒绝。
- **读写边界**：
  - 读返回本次实际收到的字节数，半帧/粘包/CRC 校验归协议层；空闲读超时抛 `TimeoutException`（不据此判设备离线）；TCP 对端有序关闭返回 `EndOfStreamException`。
  - 写入排队时取消不发送；已进入底层后失败或超时抛 `BusWriteException`（数据可能已发出），管理器回收连接且不自动重发。
- **释放与隔离**：释放管道即断开本次连接；切换项目、切仿真或退出时先撤销管道并等释放完成，失败或超时将阻止切换；重连后旧管道无法操作新连接。
- **日志分级**：`BusStateLogger` 将打开失败记为**警告**，已连接后的意外断线或释放失败记为**错误**并保留原始堆栈（详见 [logging.md](logging.md)）。

---

## 6. 持久化

- 项目 SQLite 中的可选表 `ConnectionBuses` 在首次提交非空总线列表时创建，`ConnectionDevices` 在首次保存模块时创建，两者在同一个事务内提交。
- 无这两张表的旧项目分别按空列表读取；整树重写和删除物理节点均保留总线与模块。
- 从站号无效或重复、独占总线的模块与其他模块混挂的项目禁止打开。打开时不检查型号是否有驱动；所有在线状态、占用与在途字节均只存在于内存。

---

## 7. 一键连接门面与验证

- 面向前端的一键连接/断开全部已配置物理总线能力由 `IBusCommunicationService` / `BusCommunicationService` 提供（复用内部 `ConnectionManager` 并对外暴露 `Connections` 供上层驱动共享），详见 [前端（UI）对接说明](connectivity-ui.md)。
- Easy302 的 D、M 与 Modbus 地址的对应关系在驱动库中维护，依据厂商手册 6.5 节。M 的上限还没核实，都未在真实 PLC 上实测。
- “TCP 已连接”只表示本机的连接已建立。电脑开着 TUN 模式的代理（如 Mihomo）时，代理会替不存在的设备应答，需让设备网段直连后再判断。
- 串口拔插、真实线路参数与硬件响应需在真机上补充验证。

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~BusProjectTests|FullyQualifiedName~BusDeviceTests|FullyQualifiedName~PointProbeTests|FullyQualifiedName~ConnectionManagerTests|FullyQualifiedName~BusCommunicationServiceTests"
```
