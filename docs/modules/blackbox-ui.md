# 黑匣子回放与导出 — 前端（UI）对接说明

| 项 | 内容 |
|---|---|
| 状态 | 后端回放查询、实时订阅、事故窗口导出与单元测试已就绪；前端页面按需接入 |
| 日期 | 2026-12-23 |
| 前端依赖 | 仅依赖 `SpiritualPivot.Application` 与 `SpiritualPivot.Kernel`（不需要引用 `Persistence`、`Communication` 或 `Drivers`） |
| 关联文档 | [黑匣子引擎设计](blackbox.md) · [桌面端 UI 视觉规范](../ui/visual-style.md) |

---

## 1. 前端只需要认识一个接口：`IBlackBoxQueryService`

黑匣子时间线页、事故复盘弹窗或“一键导出快照”按钮统一对接 `SpiritualPivot.Application.BlackBox.IBlackBoxQueryService`，无需关心底层 SQLite 分库、刷盘队列或临时文件原子替换：

```csharp
public interface IBlackBoxQueryService
{
    Guid RunId { get; }

    // 新事件写入内存窗后触发（调用方或后台线程）
    event Action<BlackBoxEvent>? Recorded;

    // 内存环形窗即时读取（零磁盘 IO，默认保留本次运行最近 2000 条）
    IReadOnlyList<BlackBoxEvent> GetRecent();
    IReadOnlyList<BlackBoxEvent> CaptureTail(int count);
    IReadOnlyList<BlackBoxEvent> CaptureWindow(long centerSequence, int before, int after);
    IReadOnlyList<BlackBoxEvent> GetByTarget(Guid targetId);

    // 先刷空待落盘队列，再按条件跨日检索历史 SQLite 记录
    Task<IReadOnlyList<BlackBoxEvent>> QueryHistoryAsync(
        BlackBoxQueryFilter filter, CancellationToken cancellationToken = default);

    // 将界面当前展示的事件列表导出为 JSON 或 CSV
    Task<BlackBoxExportResult> ExportAsync(
        IReadOnlyList<BlackBoxEvent> events,
        string filePath,
        BlackBoxExportFormat format,
        CancellationToken cancellationToken = default);

    // 按故障序号一键截取前后上下文窗口并导出
    Task<BlackBoxExportResult> ExportIncidentAsync(
        long centerSequence,
        int before,
        int after,
        string filePath,
        BlackBoxExportFormat format,
        CancellationToken cancellationToken = default);
}
```

### 检索过滤条件（`BlackBoxQueryFilter`）

所有字段均可选，未填时按默认 `Limit = 500` 返回按 `UtcAt ASC, RunId ASC, Sequence ASC` 排好序的事件：

| 字段 | 类型 | 说明 |
|---|---|---|
| `FromUtc` / `ToUtc` | `DateTimeOffset?` | 起止时间（自动只扫描对应 UTC 日期的 `.bb.db` 分库） |
| `ProjectId` | `Guid?` | 按当前项目筛选（未打开项目时的系统事件为 `null`） |
| `TargetId` | `Guid?` | 按单条总线、单个模块或单个通道溯源 |
| `Category` | `BlackBoxCategory?` | 按事件分类筛选 |
| `MinSeverity` | `BlackBoxSeverity?` | 最低严重度（如只看 `Warning` 以上或 `Fault` 以上） |
| `IsSimulated` | `bool?` | `false` 只看实机、`true` 只看仿真、`null` 全部显示 |
| `Keyword` | `string?` | 模糊匹配 `Summary`、`Action`、`TargetName`（已转义通配符） |
| `Limit` | `int` | 最大返回条数，默认 `500` |

---

## 2. 事件字段展示与分级配色建议

每条 `BlackBoxEvent` 的界面建议列与展示规则：

| 列名 | 绑定字段 | 展示方式 |
|---|---|---|
| 时间 | `UtcAt.ToLocalTime()` | `HH:mm:ss.fff`（跨日历史加 `MM-dd`） |
| 序号 | `Sequence` | 本次运行严格递增序号（用于定序与事故窗口定位） |
| 模式 | `IsSimulated` | `实机` / `仿真` 标签（实机与仿真必须一眼区分） |
| 分类 | `Category` | `系统` / `项目` / `操作` / `扫码` / `控制` / `总线` |
| 级别 | `Severity` | 见下表分级标签 |
| 动作 | `Action` | 稳定动作码（如 `Power.On`、`Bus.Faulted`、`Device.PingFailed`） |
| 对象 | `TargetName` | 关联总线/模块/通道名称（为空时显示 `—`） |
| 摘要 | `Summary` | 中文可读事件说明 |

### 严重度分级对照

| `Severity` | 建议中文 | 视觉提示 | 典型事件 |
|---|---|---|---|
| `Info` | 信息 | 默认中性色 | `Power.On`、`Project.Saved`、`Device.PingRecovered` |
| `Warning` | 警告 | 棕黄 / 琥珀色 | `Device.PingFailed`、`Bus.RegisterProbe`（读取失败）、`BlackBox.Dropped` |
| `Fault` | 故障 | 红色 | `Bus.Faulted`、`Power.Off` 失败、`System.DriversLoadFailed` |
| `Critical` | 严重 | 红底白字高亮 | 通道关断未确认断线、`System.UnhandledException` |

---

## 3. 事故快照与导出（JSON / CSV）

1. **导出当前列表**：用户筛选出结果或浏览本次运行记录后，调 `ExportAsync(currentEvents, path, format)`，导出内容与屏幕上看到的完全一致。
2. **事故前后窗口一键导出**：右键或选中某条故障事件，调 `ExportIncidentAsync(ev.Sequence, before: 50, after: 20, path, format)`，直接抓取故障前 50 条至故障后 20 条内存现场。
3. **文件格式与兼容性**：
   - `BlackBoxExportFormat.Json`：UTF-8（无 BOM）缩进 JSON，保留中文原文与导出元数据（`exportedAtUtc`、`runId`、`eventCount`、`events`），适合研发分析。
   - `BlackBoxExportFormat.Csv`：UTF-8 **带 BOM** 且严格遵循 RFC 4180 转义，Windows 下双击用 Excel 打开中文不乱码，适合现场归档。
   - 底层采用“写临时文件 + 原子覆盖移动”，取消或中断不会残留半截损坏文件。

---

## 4. 线程与生命周期注意事项（必看）

1. **必须切回 UI 线程刷新**：`Recorded` 会在后台线程或操作线程触发，回调内必须通过 `Dispatcher.UIThread.Post(...)` 更新绑定集合。
2. **禁止在 `Recorded` 回调里阻塞或调磁盘导出**：回调必须轻量；不要在回调内 `.Wait()` 或 `.Result`。
3. **先订阅、再读初始快照；关闭页面必须退订**：初始化时先 `+= Recorded` 再调用 `GetRecent()`（按 `Sequence` 去重），页面销毁时 `-= Recorded`。
4. **切到历史检索模式时暂停实时追加**：在查看往日 SQLite 历史时，不要把 `Recorded` 的实时事件直接混插进历史列表。
5. **遵循视觉规范**：遵循 [UI 视觉规范](../ui/visual-style.md)，界面不放常驻说明小字和多余二级标题，筛选栏字段名与控件就近排布。

---

## 5. 极简 ViewModel 对接骨架

```csharp
using System.Collections.ObjectModel;
using Avalonia.Threading;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Kernel.BlackBox;

public sealed class BlackBoxReplayViewModel : IDisposable
{
    private readonly IBlackBoxQueryService _service;
    private bool _liveMode = true;

    public ObservableCollection<BlackBoxEvent> Events { get; } = [];

    public BlackBoxReplayViewModel(IBlackBoxQueryService service)
    {
        _service = service;
        _service.Recorded += OnRecorded;
        foreach (var ev in _service.GetRecent()) Events.Add(ev);
    }

    public async Task SearchHistoryAsync(BlackBoxQueryFilter filter, CancellationToken ct = default)
    {
        _liveMode = false;
        var rows = await _service.QueryHistoryAsync(filter, ct);
        Dispatcher.UIThread.Post(() =>
        {
            Events.Clear();
            foreach (var row in rows) Events.Add(row);
        });
    }

    public Task<BlackBoxExportResult> ExportCurrentAsync(string path, BlackBoxExportFormat format, CancellationToken ct = default) =>
        _service.ExportAsync(Events.ToArray(), path, format, ct);

    public Task<BlackBoxExportResult> ExportAroundAsync(long sequence, string path, BlackBoxExportFormat format, CancellationToken ct = default) =>
        _service.ExportIncidentAsync(sequence, before: 50, after: 20, path, format, ct);

    private void OnRecorded(BlackBoxEvent ev)
    {
        if (!_liveMode) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_liveMode) return;
            if (Events.Count == 0 || Events[^1].Sequence < ev.Sequence) Events.Add(ev);
        });
    }

    public void Dispose() => _service.Recorded -= OnRecorded;
}
```

---

## 6. 前端无硬件、无磁盘独立联调方法（Mock）

前端开发回放界面时无需启动串口或写本地数据库，只需引用 `SpiritualPivot.Application`，用内存版 `BlackBoxEngine` + `BlackBoxQueryService` 即可完整演练实时推送、条件检索、窗口截取与 JSON/CSV 预览：

```csharp
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Kernel.BlackBox;

public static class MockBlackBox
{
    public static (BlackBoxEngine Engine, IBlackBoxQueryService Service) CreateDemo()
    {
        var memory = new MemoryStore();
        var engine = new BlackBoxEngine(memory, flushInterval: TimeSpan.FromMilliseconds(50));
        var busId = Guid.CreateVersion7();

        engine.Record(BlackBoxCategory.System, BlackBoxSeverity.Info, "System.Start", "程序启动");
        engine.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Power.On", "开机：全部总线已发起连接");
        engine.Record(BlackBoxCategory.Bus, BlackBoxSeverity.Warning, "Device.PingFailed", "模块“电源1”无应答：超时", busId, "电源1");
        engine.Record(BlackBoxCategory.Bus, BlackBoxSeverity.Fault, "Bus.Faulted", "总线“电源串口1”断线", busId, "电源串口1");

        return (engine, new BlackBoxQueryService(engine, memory, memory));
    }

    private sealed class MemoryStore : IBlackBoxSink, IBlackBoxQuery, IBlackBoxExporter
    {
        private readonly List<BlackBoxEvent> _items = [];
        private readonly Lock _gate = new();

        public ValueTask AppendBatchAsync(IReadOnlyList<BlackBoxEvent> events, CancellationToken ct = default)
        {
            lock (_gate) _items.AddRange(events);
            return default;
        }

        public Task<IReadOnlyList<BlackBoxEvent>> QueryAsync(BlackBoxQueryFilter filter, CancellationToken ct = default)
        {
            lock (_gate)
            {
                IEnumerable<BlackBoxEvent> q = _items;
                if (filter.Category is { } c) q = q.Where(e => e.Category == c);
                if (filter.MinSeverity is { } s) q = q.Where(e => e.Severity >= s);
                if (filter.IsSimulated is { } sim) q = q.Where(e => e.IsSimulated == sim);
                if (!string.IsNullOrWhiteSpace(filter.Keyword))
                    q = q.Where(e => e.Summary.Contains(filter.Keyword, StringComparison.OrdinalIgnoreCase));
                return Task.FromResult<IReadOnlyList<BlackBoxEvent>>(q.Take(filter.Limit).ToArray());
            }
        }

        public Task<BlackBoxExportResult> ExportAsync(IReadOnlyList<BlackBoxEvent> events, string filePath,
            BlackBoxExportFormat format, Guid? runId = null, CancellationToken ct = default)
        {
            var now = DateTimeOffset.UtcNow;
            _ = format == BlackBoxExportFormat.Json
                ? BlackBoxFormatter.FormatJson(events, now, runId)
                : BlackBoxFormatter.FormatCsv(events);
            return Task.FromResult(new BlackBoxExportResult(filePath, format, events.Count, now));
        }

        public ValueTask DisposeAsync() => default;
    }
}
```

---

## 7. 宿主（Desktop）组装

[AppBlackBox](../../src/SpiritualPivot.Desktop/Logging/AppBlackBox.cs) 在程序启动时由 `Program.Main` 调用 `AppBlackBox.Start()` 组装全局唯一实例：

- 底层组合：`SqliteBlackBoxStore`（同时实现 `IBlackBoxSink` 与 `IBlackBoxQuery`）+ `FileBlackBoxExporter` + `BlackBoxEngine` + `BlackBoxQueryService`。
- 前端页面直接通过 `AppBlackBox.QueryService` 注入到回放 ViewModel，**不要自行再建 `BlackBoxEngine` 或 `SqliteBlackBoxStore`**。
- 进程正常退出时由 `AppBlackBox.Stop()` 统一刷盘关闭；未处理异常时由 `FlushSync(1s)` 抢救遗言事件。
