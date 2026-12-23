# 项目总线与通讯连接 — 前端（UI）对接说明

| 项 | 内容 |
|---|---|
| 状态 | 后端接口与实现（`IBusCommunicationService` / `BusCommunicationService`）及单测已就绪，待前端接入按钮与状态展示 |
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

    // 一键并发连接全部尚未配置的物理总线（已连上的保持在线不重连）
    Task<CommunicationBatchResult> ConnectAllAsync(CancellationToken cancellationToken = default);

    // 取消在途连接并一键并发断开全部总线（同时清除故障态）
    Task<CommunicationBatchResult> DisconnectAllAsync(CancellationToken cancellationToken = default);

    // 单条总线按需连接 / 断开（如列表里对单条失败总线点重试）
    Task<ConnectionResult> ConnectBusAsync(Guid busId, CancellationToken cancellationToken = default);
    Task DisconnectBusAsync(Guid busId, CancellationToken cancellationToken = default);

    // 项目保存新的总线配置后，通知服务热同步（在线总线仅允许改名）
    void ReloadBuses(IEnumerable<BusDefinition> definitions);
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
  - `Outcomes`：每条总线的 `BusActionOutcome(BusId, BusName, Succeeded, Failure, ErrorMessage)`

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
| `IsAcquired` | 是否正被驱动或读取测试占用 |
| `ReleasePending` | 是否仍在等待底层句柄释放 |
| `LastError` | 中文故障原因（如缺失串口时直接列出本机现有串口，便于现场排查） |

---

## 4. 线程与生命周期注意事项（必看）

1. **必须切回 UI 线程刷新**：`StateChanged` 在后台线程触发，回调内必须通过 `Dispatcher.UIThread.Post(...)` 更新 ViewModel 属性。
2. **禁止在回调里同步阻塞**：绝不要在 `StateChanged` 里调用 `.Wait()` 或 `.Result`，否则会死锁。
3. **先订阅、再读初始快照；销毁时必须退订**：ViewModel 初始化时先 `+= StateChanged` 再调用一次 `GetSnapshot()` 渲染初值；销毁/切换项目时必须 `-= StateChanged`，防止内存泄漏。
4. **遵循视觉规范**：界面遵循 [UI 视觉规范](../ui/visual-style.md) v2.1，不出现常驻说明小字和多余二级标题；状态与错误信息清晰直接展示，失败原因用 `LastError` / `Outcomes` 按需提示。
5. **仿真模式约束**：进入仿真模式前宿主会释放通讯服务并置空；仿真期间前端应禁用或隐藏实机连接按钮，避免触碰硬件。

---

## 5. ViewModel 最小对接样板

```csharp
using System.ComponentModel;
using Avalonia.Threading;
using SpiritualPivot.Application.Connections;

public sealed class BusToolbarViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IBusCommunicationService _communication;

    public BusToolbarViewModel(IBusCommunicationService communication)
    {
        _communication = communication;
        _communication.StateChanged += OnStateChanged;
        Apply(_communication.GetSnapshot());
    }

    public CommunicationState State { get; private set; }
    public IReadOnlyList<BusStatus> Buses { get; private set; } = [];
    public bool CanConnect { get; private set; }
    public bool CanDisconnect { get; private set; }
    public string StatusText { get; private set; } = "未连接";
    public string? ErrorSummary { get; private set; }

    public async Task ConnectAllAsync()
    {
        var result = await _communication.ConnectAllAsync();
        ErrorSummary = result.AllSucceeded
            ? null
            : string.Join("；", result.Outcomes.Where(o => !o.Succeeded).Select(o => $"{o.BusName}：{o.ErrorMessage}"));
        Notify(nameof(ErrorSummary));
    }

    public async Task DisconnectAllAsync()
    {
        var result = await _communication.DisconnectAllAsync();
        ErrorSummary = result.AllSucceeded
            ? null
            : string.Join("；", result.Outcomes.Where(o => !o.Succeeded).Select(o => $"{o.BusName}：{o.ErrorMessage}"));
        Notify(nameof(ErrorSummary));
    }

    public void Dispose() => _communication.StateChanged -= OnStateChanged;

    private void OnStateChanged(CommunicationSnapshot snapshot) =>
        Dispatcher.UIThread.Post(() => Apply(snapshot));

    private void Apply(CommunicationSnapshot snapshot)
    {
        State = snapshot.State;
        Buses = snapshot.Buses;
        CanConnect = snapshot.CanConnect;
        CanDisconnect = snapshot.CanDisconnect;
        StatusText = snapshot.State switch
        {
            CommunicationState.NoBuses => "未配置总线",
            CommunicationState.Connecting => $"连接中 ({snapshot.ConnectedCount}/{snapshot.TotalCount})",
            CommunicationState.Connected => $"已连接 ({snapshot.ConnectedCount}/{snapshot.TotalCount})",
            CommunicationState.PartiallyConnected => $"部分已连接 ({snapshot.ConnectedCount}/{snapshot.TotalCount})",
            CommunicationState.Disconnecting => "断开中",
            CommunicationState.Faulted => "连接故障",
            _ => "未连接"
        };
        Notify(nameof(State), nameof(Buses), nameof(CanConnect), nameof(CanDisconnect), nameof(StatusText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}
```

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

## 7. 宿主（Desktop）组装参考

在 `SpiritualPivot.Desktop`（唯一同时引用 `Persistence`、`Communication` 与界面层的工程）中，打开项目或切回实机时创建服务，项目保存总线配置后调用 `ReloadBuses`，切项目/切仿真/退出时 `await service.DisposeAsync()`：

```csharp
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Communication;
using SpiritualPivot.Persistence;

// 1. 打开项目后创建通讯服务（直接读取项目已保存的物理总线）
var project = TopologyProject.Open(projectDbPath);
var communication = new BusCommunicationService(new TransportFactory(), project);

// 2. 把 IBusCommunicationService 交给前端 ViewModel（前端只见接口）
var toolbarVm = new BusToolbarViewModel(communication);

// 3. 项目在拓扑/连接管理页保存新总线配置后同步
communication.ReloadBuses(project.GetBuses());

// 4. 上层协议或读取测试共享同一批已连接的总线，不重复开串口
// await using var pipe = communication.Connections.Acquire(busId);

// 5. 切换项目、切仿真或程序退出时释放全部物理连接
toolbarVm.Dispose();
await communication.DisposeAsync();
```
