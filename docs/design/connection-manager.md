# 项目总线与连接管理

在桌面侧边栏打开“连接管理”，新增串口或 TCP 客户端总线，保存项目后点击“连接”。空项目也能配置。打开项目不会自动连接，建立连接不会主动发送任何报文。

## 项目配置

每条总线有独立的 UUID v7。名称在同一项目内唯一，改名保留 ID。相同串口或相同的 TCP 地址与端口只能配置一次。Windows 串口名统一为 `COM3` 这样的形式，TCP 使用 IPv4 或 IPv6 地址。配置随项目保存，串口已打开和 TCP 已连接都只描述链路状态。

| 参数 | 默认值 | 说明 |
|---|---|---|
| 串口 | 9600、8N1、无流控 | 端口手动填写，数据位 5–8，校验可选无、奇、偶，停止位 1 或 2，流控支持 XON/XOFF 和 RTS/CTS |
| TCP | 无默认地址或端口 | 软件主动连接远端 IP，端口 1–65535 |
| 连接、读取、写入超时 | 5000、3000、3000 ms | 按总线设置，适用于单次操作。完整报文或业务请求的截止时间由上层控制 |

配置由 [BusDefinition](../../src/SpiritualPivot.Application/Connections/BusDefinition.cs) 校验，与物理拓扑和 `ChannelTwin` 独立。通过 [TopologyEditor](../../src/SpiritualPivot.Application/Topology/TopologyEditor.Buses.cs) 编辑，和通道、控制组共用保存与放弃流程。在线时可改名，修改端点、超时或删除前先断开。已改参数的草稿保存前不能连接。

项目 SQLite 的可选表 `ConnectionBuses` 在第一次提交非空总线列表时创建。没有该表的项目按空列表读取，既有拓扑版本和物理编号文件格式不变。存储层在事务内核对已保存的总线基线，过期实例需要重载。整树重写和删节点都保留总线。连接、占用、故障和正在传输的数据只存在于内存。

## 总线上的模块

在“连接管理”左侧选中总线，右侧列出挂在上面的模块。模块在代码中是 [DeviceDefinition](../../src/SpiritualPivot.Application/Devices/DeviceDefinition.cs)。能否共用总线由型号决定。

| 型号 | 从站号 | 一条总线上能挂几个 |
|---|---|---|
| 有从站号 | 必填，从 1 到该型号的上限，同一条总线上不能重复 | 多个，可以一次新增一批，从站号连续 |
| 没有从站号 | 不填 | 1 个，独占总线 |

- 可选型号列在 `DeviceModel.All`，目前只有汇川 Easy302，从站号 1 至 247。`MaxStation` 为 null 的型号独占总线。
- 一次新增多个时，名称后加上从站号，例如“电源-02”。其中一个有冲突，整批都不加入。
- 名称在同一条总线上唯一。不同总线可以使用相同的名称和从站号。
- 删除总线时，挂在上面的模块一起删除。
- “串口已打开”和“TCP 已连接”不代表模块有应答，用下面的读取测试确认。程序目前不会自动与模块通信。

模块随项目保存在可选表 `ConnectionDevices`，第一次保存模块时创建，与总线在同一个事务内提交。没有该表的项目按没有模块读取。模块对总线的归属在提交时检查，不认识模块的旧版程序仍可修改总线，但删除挂着模块的总线会保存失败。型号不受支持或从站号无效的项目不能打开。

## 读取测试

选中模块后点“读取测试”，填写起始 D 寄存器和数量，向该从站读一次。它用来确认接线、串口参数和从站号，只读不写，也不要求 PLC 里有专门的程序。由 [RegisterProbe](../../src/SpiritualPivot.Drivers/RegisterProbe.cs) 实现，走 Modbus RTU 功能码 3，一次最多 125 个，D0 至 D7999 对应保持寄存器 0 至 7999。

| 提示 | 说明什么 |
|---|---|
| 已应答 | 线路已通。和 PLC 编程软件里的值核对一次，确认寄存器地址也对 |
| 没有应答 | 一个字节也没收到。检查接线、从站号、PLC 是否处于 RUN（STOP 时通信也会停止），以及模块的串口是否设为 Modbus-RTU 从站 |
| 收到了数据，但不是有效的应答 | 有信号但对不上。检查波特率、数据位、校验和停止位 |
| 有应答，但拒绝读取这个地址 | 线路已通，换一个寄存器 |

- 总线参数要先保存。没有连接时临时打开，读完关闭；已经连接时，读完恢复连接。总线正被占用或处于仿真时不能测试。
- 等待时间由总线的读取超时决定。关闭窗口立即停止等待。
- 读数按有符号 16 位显示，并附十六进制原值。每次测试收发的原始字节记入日志，来源为“连接”。
- D 寄存器与 Modbus 地址的对应关系依据汇川《H5U&Easy 系列可编程逻辑控制器编程与应用手册》6.5 节，尚未在真机上试过。

## 打开失败与日志

配置允许离线保存。每次点击连接时，Windows 适配器先查询目标 COM 设备。系统明确报告端口不存在时，直接返回 `PortNotFound` 并列出电脑上现有的串口，不调用 `SerialPort.Open()`。只有实际打开成功才进入已连接状态。检查后拔出、端口占用和 TCP 拒绝连接也会返回失败结果。排除故障后可手动重试，其他总线保持原状态。

桌面端通过 `TryConnectAsync` 取得结果。打开失败由 [BusStateLogger](../../src/SpiritualPivot.Desktop/Logging/BusStateLogger.cs) 记录，界面仅显示提示。可在侧边栏“日志”的“警告”中查看缺失串口。若底层确实抛出异常，详情保留原始堆栈。连接建立后的意外断开和释放失败记为错误。日志按天保存在 `%LOCALAPPDATA%\Spiritual Pivot\logs`。

## 在上层使用管道

桌面端在项目切换时创建一个 [ConnectionManager](../../src/SpiritualPivot.Application/Connections/ConnectionManager.cs)，提交成功后通过 `ApplyDefinitions` 同步配置。仿真期间没有这个实例，总线显示“仿真时停用”，规则见 [实机与仿真](device-access.md)。新增协议服务应通过 [IConnectionManager](../../src/SpiritualPivot.Application/Connections/ConnectionContracts.cs) 复用当前项目实例，设备驱动按 [硬件接入约定](device-access.md) 编写。独立宿主的组装方式如下。

```csharp
await using var manager = new ConnectionManager(new TransportFactory(), project.GetBuses());
var result = await manager.TryConnectAsync(busId, cancellationToken);
if (!result.Success) return;
await using var pipe = manager.Acquire(busId);
var buffer = new byte[1024];
int received = await pipe.ReadAsync(buffer, cancellationToken);
```

- `BusId` 由调用方选定。管理器不会按名称、物理节点或设备地址寻找总线。
- 通过 `result.Failure` 读取错误分类、中文原因和原始异常。调用方取消仍按 `OperationCanceledException` 处理。原有 `ConnectAsync` 和 `OpenAsync` 保留失败时抛出异常的契约。
- 一次连接只授予一个读写会话。多个站点共享同一串口时，让一个协议会话统一收发和匹配回复。可以同时进行一次读和一次写，多个写请求串行执行，重复取得管道或并发读取会被拒绝。
- 读取返回本次实际收到的字节数。半帧、合并帧、校验、站号和设备返回码均由协议层处理。空闲读超时抛出 `TimeoutException`，不据此推断设备离线。TCP 对端有序关闭在读取时产生 `EndOfStreamException`。没有后台心跳或设备探测。
- 写入完成表示本地提交。排队时取消不发送。已进入适配器后写入失败或超时会抛出 `BusWriteException`，数据可能已经发出，管理器会回收连接且不自动重发。上层需先核对设备实际状态。
- 释放管道会断开本次连接。切换页面、放弃编辑和在线改名保留连接。切换项目、切到仿真或退出时先撤销管道并等待资源释放。超时或失败会阻止切换，旧句柄回收前禁止重用。重连后旧管道不能操作新连接。

## 验证

```powershell
dotnet build SpiritualPivot.slnx
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~BusProjectTests|FullyQualifiedName~BusDeviceTests|FullyQualifiedName~RegisterProbeTests|FullyQualifiedName~ConnectionManagerTests|FullyQualifiedName~LoggingTests"
```

[项目测试](../../tests/SpiritualPivot.Kernel.Tests/BusProjectTests.cs) 和 [模块测试](../../tests/SpiritualPivot.Kernel.Tests/BusDeviceTests.cs) 使用临时项目库。[连接测试](../../tests/SpiritualPivot.Kernel.Tests/ConnectionManagerTests.cs) 使用模拟传输和本机 TCP 回环。[读取测试](../../tests/SpiritualPivot.Kernel.Tests/RegisterProbeTests.cs) 使用虚拟从站。串口驱动、实际线路参数、拔插与硬件响应需要另行在获准的设备上验证。
