# 产品 CAN 通讯内核框架设计

| 项 | 内容 |
|---|---|
| 状态 | 内核 CAN 帧与协议模型（`CanFrame`、`CanProtocol`、`CanSignalCodec`）、`.canproto` v1 只读 JSON 加载器（`CanProtocolFormat`）及硬件无关 `ICanBus` + 收发分离运行时（`CanBusRuntime`）均已实现并通过全量单元测试；**真实 CAN 卡适配与产品位绑定尚未接入，当前无法与真实产品通信** |
| 日期 | 2026-12-27 |
| 涉及工程 | `Kernel`（`Can`）、`Persistence`（`CanProtocolFormat`）、`Application`（`Can`） |

---

## 1. 分层架构与设计原则

与产品通信的 CAN 协议千变万化，不能把报文 ID、字节位置和换算系数写死在代码里。项目采用**数据驱动协议表 + 硬件无关端口 + 收发分离 Actor** 三层解耦设计：

```mermaid
flowchart LR
    File[".canproto v1 JSON"] --> Persistence["Persistence (CanProtocolFormat)"]
    Persistence --> Kernel["Kernel/Can (CanFrame / CanProtocol / CanSignalCodec)"]
    Runtime["Application/Can (CanBusRuntime RX/TX Actor)"] --> Kernel
    Runtime -->|ICanBus| Adapter["未来驱动层 (ZLG / Peak / SocketCAN 等)"]
```

- **`Kernel/Can`（零外部依赖）**：只定义不可变值对象与纯位域算法，不碰 `System.IO`、`System.Net`、`System.Threading` 与任何 CAN 卡厂商 SDK（由 `KernelBoundaryTests` 编译期守卫）。
- **`Persistence/CanProtocolFormat`（只读加载）**：将外部 `.canproto` v1 JSON 文件严格解析为 `CanProtocol`，新增或调整产品协议只需改配置文件。
- **`Application/Can`（`ICanBus` + `CanBusRuntime`）**：定义硬件无关端口与并发收发运行时，把“如何解包”与“用什么 CAN 卡”彻底隔离。

---

## 2. 内核模型与 Intel / Motorola 位域规范

### 2.1 `CanFrame`、`CanProtocol` 与 `CanSignalCodec`

- **`CanFrame`**：不可变值对象，支持标准 11 位 ID（`0..0x7FF`）、扩展 29 位 ID（`0..0x1FFFFFFF`）、经典 CAN（`0..8` 字节，含空载荷 RTR）及 CAN FD（`0..8, 12, 16, 20, 24, 32, 48, 64` 字节，禁止 RTR）；不携带时间戳，接收时间由运行层单调时钟统一标记。
- **`CanSignalSpec` / `CanMessageSpec` / `CanProtocol`**：构造时严格校验 ID 范围、载荷长度、非零比例因子、信号位宽（`Unsigned`/`Signed` `1..64`、`Float32` `32`、`Float64` `64`）、无位域越界与无信号位重叠；标准帧与扩展帧允许共用同一数值 ID。
- **`CanSignalCodec`**：
  - **解码（`Decode`）**：提取未符号扩展原始位（`RawBits`），按值类型解释并应用 `Value = raw * Scale + Offset` 与 `ValueTable`；遇到不匹配 ID、经典/CAN FD 帧类型不匹配（`IsFd != spec.IsFd`）、RTR、短载荷或非有限浮点（`NaN`/`Infinity`）立即抛异常（内核使用 `FormatException` / `ArgumentException`）。
  - **编码（`Encode`）**：**要求传入报文的全部信号**（遗漏时列出全部缺失信号名报错，禁止静默按 `0` 发送），拒绝未知信号、非有限值及超 `Min`/`Max`；宽信号使用 `Math.ScaleB` 严格开区间上界检查，避免 `double` 舍入导致 `2^60` 溢出回绕。

### 2.2 Intel 与 Vector DBC Motorola（锯齿）位序示例

- **Intel（小端，LSB 优先）**：从 `StartBit` 起依次递增 `pos = StartBit + i`（`i = 0..BitLength-1`），`byte = pos >> 3`、`bit = pos & 7`。
- **Motorola（Vector DBC `@0` 锯齿大端，MSB 优先）**：`StartBit` 为最高有效位（MSB）所在位置；每向低位走 1 步，字节内 `bitInByte` 减 1，跨过 `0` 后进入下一字节 `byteIndex + 1` 的 `bit 7`。
  - **跨字节示例**：`StartBit = 3`、`BitLength = 12`、数值 `0xABC`（`1010_1011_1100`）：高 4 位 `0xA` 写入 `byte 0` 的 `bit 3..0`（`0x0A`），低 8 位 `0xBC` 写入 `byte 1` 的 `bit 7..0`（`0xBC`）。

---

## 3. `.canproto` v1 协议文件格式

`CanProtocolFormat.Load`（最大 4 MB，UTF-8，允许 JSON 注释与尾随逗号，严格拒绝未知/重复字段与高于 `1` 的版本）：

```json
{
  "version": 1,
  "name": "OBC 老化协议",
  "messages": [
    {
      "name": "Telemetry",
      "id": "0x18FF50E5",
      "extended": true,
      "length": 8,
      "signals": [
        { "name": "Voltage", "startBit": 0, "bitLength": 16, "scale": 0.1, "offset": 0, "unit": "V" },
        { "name": "Temp", "startBit": 23, "bitLength": 12, "byteOrder": "motorola", "valueType": "signed", "scale": 0.5, "offset": -40, "unit": "℃" },
        { "name": "Mode", "startBit": 32, "bitLength": 4, "valueTable": { "0": "Idle", "1": "Run" } }
      ]
    }
  ]
}
```

- `id` 支持非负十进制整数或 `"0x..."` 十六进制字符串；`extended` / `fd` 默认 `false`；`byteOrder` 默认 `"intel"`；`valueType` 默认 `"unsigned"`；`scale` 默认 `1`；`offset` 默认 `0`。

---

## 4. `ICanBus` 契约与 `CanBusRuntime` 并发运行时

### 4.1 `ICanBus` 行为契约

- `Closed`：在 Bus-Off 或不可恢复断线时触发取消。
- `SendAsync`：响应取消；运行时保证同一时刻最多一个 `SendAsync` 与一个 `ReceiveAsync` 并发。
- `ReceiveAsync`：总线空闲时持续等待，仅在取消或致命故障时抛异常。
- 生命周期：`ICanBus` 由调用方创建和释放，`CanBusRuntime.DisposeAsync()` 不会释放外部总线。

### 4.2 `CanBusRuntime` 运行规则

- **收发分离**：独立 `RxLoopAsync` 与串行队列 `TxLoopAsync` 并行运行；单帧发送失败仅使对应调用者失败，不拖垮后续发送；`RxLoopAsync` 或 `TxLoopAsync` 任一循环一旦致命退出，均通过 `TerminateRuntime()` 对称收尾——立即取消 `_stop` 联动停止对端循环、关闭并排空待发队列、报错所有挂起请求并完成 `Completion` 供上层回收重连。
- **时效性门禁（`TryGetLatest`）**：每条成功解码的报文均由接收循环使用构造时锚定的单调时钟打上 `ReceivedAt`；调用 `TryGetLatest(..., maxAge, out ...)` 时，若数据超过 `maxAge` 或总线已停止一律返回 `false`，杜绝过期数据冒充实时值。非有限浮点帧记警告日志并丢弃，不覆盖已有快照。
- **无竞态请求应答（`RequestAsync`）**：先登记匹配谓词再入队发送，且超时计时在发送前启动并贯穿发送与等待全程；调用者取消或超时后，底层遗留任务若随后失败会被安全吸收，不触发未观察异常。

---

## 5. 当前未包含范围

以下能力**不包含**在本次基础框架内，因此**目前尚无法与真实产品通信**：

- 复用信号（Multiplexed Signals）
- 周期性自动发送（Periodic TX Scheduler）
- `.dbc` 原生文件导入
- ISO-TP（ISO 15765-2）多帧重组与 UDS 诊断服务
- 真实 CAN 卡硬件适配器（如 ZLG / Peak / SocketCAN）
- 产品位与 CAN 节点/协议的拓扑映射与界面配置

---

## 6. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~Tests.Can|FullyQualifiedName~KernelBoundaryTests|FullyQualifiedName~FunctionBoundaryTests"
```
