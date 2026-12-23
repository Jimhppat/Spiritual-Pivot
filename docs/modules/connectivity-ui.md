# 项目总线与通讯连接 — 前端（UI）对接说明

| 项 | 内容 |
|---|---|
| 状态 | 后端服务及单测已就绪；主窗体控制栏的“开机 / 关机”按钮、总线状态与应答延迟已接入，待真机联调 |
| 日期 | 2026-12-23 |
| 前端依赖 | 仅依赖 `SpiritualPivot.Application`（不需要引用 `Communication`、`Persistence` 或 `Drivers`） |
| 关联文档 | [项目总线、模块与连接管理设计](connectivity.md) · [桌面端 UI 视觉规范](../ui/visual-style.md) |

---

## 1. 前端只需要认识一个接口：`IBusCommunicationService`

前端页面（例如“启动连接 / 断开连接”总控按钮及总线状态区）统一对接 `SpiritualPivot.Application.Connections.IBusCommunicationService`，不需要关心串口打开细节、TCP 套接字或并发锁：

```csharp
public interface IBusCommunicationService : IAsyncDisposable
{
    // 立即读取当前聚合状态与逐条物理总线快照
    CommunicationSnapshot GetSnapshot();

    // 任一总线状态变化或配置更新时触发（后台线程）
    event Action<CommunicationSnapshot>? StateChanged;

    // 一键并发连接全部尚未连接的物理总线（已连上的保持在线不重连），except 中的跳过
    Task<CommunicationBatchResult> ConnectAllAsync(IReadOnlySet<Guid>? except = null, CancellationToken cancellationToken = default);

    // 取消在途连接并一键并发断开全部总线（同时清除故障态）
    Task<CommunicationBatchResult> DisconnectAllAsync(CancellationToken cancellationToken = default);

    // 单条总线按需连接 / 断开（如列表里对单条失败总线点重试）
    Task<ConnectionResult> ConnectBusAsync(Guid busId, CancellationToken cancellationToken = default);
    Task DisconnectBusAsync(Guid busId, CancellationToken cancellationToken = default);

    // 项目保存新的总线和模块后，通知服务热同步（在线总线仅允许改名）
    void ReloadBuses(IEnumerable<BusDefinition> definitions, IEnumerable<DeviceDefinition>? devices = null);

    // 与延迟监测轮流使用总线（读取测试和扫描设备用），总线未被监测时传入 null
    Task<T> RunExclusiveAsync<T>(Guid busId, Func<IBytePipe?, Task<T>> action, CancellationToken cancellationToken = default);
}
```

### 核心快照与返回模型

- **`CommunicationSnapshot`**：
  - `State`：`CommunicationState`（见第 2 节 7 种状态）
  - `Buses`：`IReadOnlyList<BusStatus>`（按项目保存顺序排列的逐条物理总线状态）
  - `TotalCount` / `ConnectedCount` / `FaultedCount`：总数、已连数、故障数
  - `CanConnect` / `CanDisconnect`：已按状态算好的按钮可用性，可直接绑定 `IsEnabled`
- **`CommunicationBatchResult`**（`ConnectAllAsync` / `DisconnectAllAsync` 返回值）：
  - `AllSucceeded` / `SucceededCount` / `FailedCount`
  - `Outcomes`：每条总线的 `BusActionOutcome(BusId, BusName, Succeeded, Failure, ErrorMessage, Canceled)`。`Canceled` 为真表示连接途中被主动取消，不按失败提示

---

## 2. 七种聚合状态的界面展示与按钮控制对照表

| `State` | 建议主状态文案 | 辅助展示 | 启动连接按钮（`CanConnect`） | 断开连接按钮（`CanDisconnect`） |
|---|---|---|---|---|
| `NoBuses` | 未配置总线 | 引导去“连接管理”配置 | 禁用 | 禁用 |
| `Disconnected` | 未连接 | 共 `TotalCount` 条总线 | **启用**（启动连接） | 禁用 |
| `Connecting` | 连接中… | `ConnectedCount / TotalCount` | 禁用 | **启用**（取消连接） |
| `Connected` | 已连接 | `ConnectedCount / TotalCount` | 禁用 | **启用**（断开连接） |
| `PartiallyConnected` | 部分已连接 | `ConnectedCount / TotalCount`，标出故障总线原因 | **启用**（重试未连总线） | **启用**（全部断开） |
| `Disconnecting` | 断开中… | 等待资源释放 | 禁用 | 禁用 |
| `Faulted` | 连接故障 | 展示故障总线的 `LastError` | **启用**（重新连接） | **启用**（清除故障） |

三条行为保证（后端已内置，前端无需手写防抖或状态锁）：
1. **重复点击幂等**：连点两次“启动连接”不会开出双连接；已连上的总线不会断开重连。
2. **单条故障不拖垮其余总线**：例如 3 条总线中 `COM4` 没插线，另外 2 条照常连上，整体进入 `PartiallyConnected`；插回 `COM4` 后再点一次“启动连接”，仅重连 `COM4`。
3. **连接途中点断开安全收尾**：立刻取消在途连接并等所有底层句柄释放干净，不会残留占用串口。

---

## 3. 单条物理总线展示（`BusStatus`）

每条总线包含以下只读字段，供前端列表或悬浮详情展示：

| 字段 | 说明 |
|---|---|
| `Name` | 总线名称（如“电源串口1”） |
| `Kind` | `"串口"` 或 `"TCP"` |
| `EndpointSummary` | 格式化端点（如 `COM3 · 9600 8N1` 或 `192.168.1.10:502`） |
| `State` | `Disconnected` / `Connecting` / `Connected` / `Disconnecting` / `Faulted` |
| `IsAcquired` | 是否正被驱动或读取测试占用，延迟监测不算占用 |
| `ReleasePending` | 是否仍在等待底层句柄释放 |
| `Link` | 综合连接与模块应答得出的总线状况，见第 5 节 |
| `Latency` | 模块应答延迟，规则见 [连接管理设计](connectivity.md)。未连接或第一轮还没测完时为 null |
| `LastError` | 中文故障原因（如缺失串口时直接列出本机现有串口，便于现场排查） |

---

## 4. 线程与生命周期注意事项（必看）

1. **必须切回 UI 线程刷新**：`StateChanged` 在后台线程触发，回调内必须通过 `Dispatcher.UIThread.Post(...)` 更新 ViewModel 属性。
2. **禁止在回调里同步阻塞**：绝不要在 `StateChanged` 里调用 `.Wait()` 或 `.Result`，否则会死锁。
3. **先订阅、再读初始快照；销毁时必须退订**：ViewModel 初始化时先 `+= StateChanged` 再调用一次 `GetSnapshot()` 渲染初值；销毁/切换项目时必须 `-= StateChanged`，防止内存泄漏。
4. **遵循视觉规范**：界面遵循 [UI 视觉规范](../ui/visual-style.md) v2.1，不出现常驻说明小字和多余二级标题；状态与错误信息清晰直接展示，失败原因用 `LastError` / `Outcomes` 按需提示。
5. **仿真模式约束**：进入仿真模式前宿主会释放通讯服务并置空；仿真期间前端应禁用或隐藏实机连接按钮，避免触碰硬件。

---

## 5. 控制栏的开机、关机与总线状态

主窗体控制栏右端依次是电源灯、总线灯、“开机”和“关机”，在所有页面都可用，由 [BusPowerViewModel](../../src/SpiritualPivot.Desktop/ViewModels/BusPowerViewModel.cs) 对接本服务。

### 开机与关机

- **开机不要求总线打开**。按下即为已开机，按钮随即锁定，同时尝试打开全部总线。没打开的总线不拦截、不弹窗，名称和原因记入日志，来源为“运行”。
- 有未保存的新增、修改或删除的总线不会打开，同样记入日志，保存后可在连接管理页单独连接。
- 没有打开的总线不会自动重试。排除故障后在连接管理页点“连接”，或关机后重新开机。
- **关机**关闭全部总线。总线释放失败时弹出原因。连接途中也可以关机。
- 切换项目、切换实机与仿真后回到关机状态。未打开项目或处于仿真时，两个按钮都锁定，不显示指示灯。
- 按钮文字始终是“开机”和“关机”。可点时开机为绿色、关机为红色，锁定时为对应的浅色。

### 总线状态

| 指示灯 | 绿 | 红 | 灰 |
|---|---|---|---|
| 电源灯 | 已开机 | 已关机 | — |
| 总线灯 | 已开机，至少一条总线的 `Link` 为 `Online` | 已开机，没有一条总线连上，或项目没有配置总线 | 没有开机，或开机后第一轮结果还没出来 |

总线灯按设备是否应答判断。串口已打开但设备没有应答，不算连上。没有开机时，在连接管理页单独连接总线不会点亮它。

鼠标悬停在电源灯上显示“已开机”或“已关机”，悬停在总线灯上列出项目已保存的全部总线，每行是“名称 --- 延迟或状态”。文字和颜色由 [BusLine](../../src/SpiritualPivot.Desktop/ViewModels/BusLine.cs) 根据 `BusStatus.Link` 和 `Latency` 得出，色值见 [视觉规范](../ui/visual-style.md)。

| 显示 | 颜色 | `Link` | 含义 |
|---|---|---|---|
| 100 ms 以内 | 绿 | `Online` | 模块已应答。挂多个模块时取最慢的一台 |
| 101–300 ms | 蓝 | `Online` | 同上 |
| 301–500 ms | 棕黄 | `Online` | 同上 |
| 大于 500 ms | 红 | `Online` | 同上 |
| `18 ms（1 台无应答）` | 红 | `Online` | 部分模块没有应答 |
| `--` | 黑 | `Online` | 已连接，但没有挂模块，不测延迟 |
| 未连接 | 灰 | `NotConnected` | 没有发起连接，或已主动断开 |
| 超时 | 红 | `TimedOut` | 发起了连接但没有连上，包括串口不存在、远端拒绝；或总线已打开，但模块从未应答 |
| 断线 | 红 | `Lost` | 连上之后中途断开；或模块应答过，现在不再应答 |
| 占用 | 棕黄 | `Occupied` | 串口被其他程序占用，或没有访问权限 |
| 连接中、测量中、断开中 | 黑 | `Connecting`、`Measuring`、`Disconnecting` | 正在进行 |

- 延迟按显示的整数毫秒分级。
- 具体原因见连接管理页和日志。连接管理页的故障状态使用同样的“超时、断线、占用”。
- TCP 没有“占用”。设备只允许一个连接时，表现为远端拒绝或连上后被断开，分别显示超时和断线。

---

## 6. 前端无硬件独立联调方法（Mock）

前端开发界面时**无需插串口或连设备**，直接用后端的 `BusCommunicationService` 传入一个极简假 `ITransportFactory`，即可测出 `Connecting` / `Connected` / `PartiallyConnected` / `Faulted` / `Disconnecting` 全部状态：

```csharp
using SpiritualPivot.Application.Connections;

public static class MockBusCommunication
{
    public static BusCommunicationService CreatePartialFaultDemo()
    {
        BusDefinition[] buses =
        [
            new(Guid.CreateVersion7(), "电源串口1", new SerialEndpoint("COM3")),
            new(Guid.CreateVersion7(), "PLC 网关", new TcpClientEndpoint("192.168.1.10", 502)),
        ];
        return new BusCommunicationService(new DemoTransportFactory(), buses);
    }

    private sealed class DemoTransportFactory : ITransportFactory
    {
        public ValueTask<IBytePipe> OpenAsync(BusEndpoint endpoint, CancellationToken ct) =>
            throw new NotSupportedException();

        public async ValueTask<TransportOpenResult> TryOpenAsync(BusEndpoint endpoint, CancellationToken ct)
        {
            await Task.Delay(300, ct);
            if (endpoint is TcpClientEndpoint)
                return new(new ConnectionFailure(ConnectionErrorCode.ConnectionRefused, "远端拒绝连接，请检查设备和端口。"));
            return new(new DummyPipe());
        }
    }

    private sealed class DummyPipe : IBytePipe
    {
        private readonly CancellationTokenSource _closed = new();
        public CancellationToken Closed => _closed.Token;
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => default;
        public ValueTask DisposeAsync() { _closed.Cancel(); _closed.Dispose(); return default; }
    }
}
```

---

## 7. 宿主（Desktop）组装

[ConnectionPageViewModel](../../src/SpiritualPivot.Desktop/ViewModels/ConnectionPageViewModel.cs) 在打开项目或切回实机时创建服务，保存后调用 `ReloadBuses`，切换项目、切到仿真或退出时释放服务。

- **一个项目只创建一个服务**。连接管理页、读取测试和控制栏按钮共用它，底层管理器从 `Connections` 取得。另建一个会让两处争抢同一个串口。
- 服务更换时通过 `ServiceChanged` 通知控制栏，停用时传 null。
- `DisposeAsync` 释放超时会抛出异常，服务保持可用，可以再次释放。句柄没有释放完之前不会返回成功。
