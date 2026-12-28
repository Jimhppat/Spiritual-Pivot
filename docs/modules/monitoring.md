# 产品监控与自适应看板设计

| 项 | 内容 |
|---|---|
| 状态 | 监控投影、自适应排版计算、柜体胶囊滑块、监控看板、产品悬浮窗与详情窗体已实现；产品格当前为“空闲”占位，实时工况待接入 |
| 日期 | 2026-12-28 |
| 技术栈 | .NET 10 / C# 14 / Avalonia 12 |
| 涉及工程 | `Application`、`Desktop` |

---

## 1. 模块定位与边界

产品监控页负责在有限屏幕空间内，按真实物理顺序清晰展示**当前柜体的全部层与产品位**，支持多柜快速切换、不等长层展示与密集矩阵自动收紧排版。

- **管什么**：把拓扑树投影为只读监控快照（`MonitorProjection`）、根据视口与产品数量计算格宽/间距/字体档位（`MonitorLayoutCalculator`）、柜体切换控件（`CabinetCapsuleSlider`）与自适应矩阵看板（`AdaptiveMonitorBoard`）。
- **不管什么**：拓扑编辑与保存（见 [topology.md](topology.md)）、底层通道采样（见 [device-access.md](device-access.md)）、全局配色与字重规范（见 [docs/ui/visual-style.md](../ui/visual-style.md)）。

```mermaid
flowchart LR
    Tree["Kernel (TopologyTree)"]
    Proj["Application (MonitorProjection)"]
    Calc["Application (MonitorLayoutCalculator)"]
    VM["Desktop (MonitorPageViewModel)"]
    View["Desktop (CabinetCapsuleSlider + AdaptiveMonitorBoard)"]

    Tree --> Proj
    Proj --> VM
    VM --> View
    View -->|视口尺寸变化| Calc
    Calc -->|格尺寸 / 列数 / 间距| View
```

---

## 2. 监控投影规则（`MonitorProjection`）

- 一次只展示**一个柜体**，按柜体物理编号升序生成柜体标签供顶部 `CabinetCapsuleSlider` 切换。
- **启用层（`EnableLayer == true`）**：保留柜体下每一真实层（含空层），层内按深度优先物理顺序展平所有 `ProductPosition`；槽位与治具保留拓扑归属，监控界面不单独显示其标题。
- **未启用层（`EnableLayer == false`）**：以柜体自身标识生成一个无层号显示分区（`ShowLayerNumbers = false`），隐藏左侧层号条并释放其列宽，不凭空制造虚拟层节点。
- 短层保留真实空白，不补虚假产品格。

---

## 3. 自适应排版与交互（`MonitorLayoutCalculator` / 自定义控件）

- **统一尺寸**：同柜所有层采用统一产品格尺寸，避免视觉错位。
- **渐进收紧**：空间不足时按视口尺寸依次收紧间距、投影与格尺寸；到达可读下限后保持下限并启用纵向滚动。
- **柜体胶囊滑块（`CabinetCapsuleSlider`）**：固定在内容区左上方与层容器左沿对齐，支持点击、拖动吸附与键盘方向键切换（底部信息栏的实机/仿真切换也复用其紧凑模式 `IsCompact = true`）。
- **控制台入口**：与滑块同一行，靠最右端，与层容器右沿对齐，打开当前柜体的[控制台窗体](device-access.md#控制台窗体)。柜体多到放不下时滑块横向滚动，按钮保持可见。
- **视觉与反馈**：遵循 [UI 视觉规范](../ui/visual-style.md) 工业新野兽派基准（黑底荧光黄层号、悬停荧光黄、选中信号橙）。

---

## 4. 产品悬浮窗与详情

- **悬停**：显示产品位、SN、控制组、配方和通道状态。移开、滚动、切换柜体或双击时关闭。
- **单击**：选中或取消选中。
- **双击**：选中该产品并打开只读详情窗体，同一时间只开一个。两次按下必须落在同一格。
- **详情**：物理路径、全部条码槽位与来源会话、控制组与温区、配方与未就绪原因、通道映射与阶段。

数据来源分三类，互不混存：

| 数据 | 来源 | 刷新时机 |
|---|---|---|
| 路径、分区、通道映射 | 已保存的项目（`MonitorProductInfo`） | 打开、保存项目，切换模式，进入监控页 |
| 条码 | 扫码会话（`MonitorScanLookup`） | 进入监控页；监控页显示时保存项目或切换模式；控制台扫码结束 |
| 配方、通道阶段 | 控制台中该组选择的配方与当前运行层 | 每次打开悬浮窗或详情时读取 |

### 4.1 条码取哪一次

- 会话文件从新到旧逐个查，每个产品取**第一个**匹配的会话：项目、产品位和条码数都要一致。
- 正在使用的会话按它自己的新旧排队，用内存副本代替被占用的文件。打开历史会话不会盖过更新的会话。
- 最近会话被清空或没扫满时照实显示，不用更早的条码补。
- 实机与仿真各查各的目录，见 [scanning.md](scanning.md)。
- 遇到读不了的文件就停止往前查：已查到的保留，其余显示“无法读取”。日志只记文件和错误类型，不记条码。

### 4.2 配方归属

产品的配方取自它所在的末级控制组。上级组选了配方，不会自动算到下级组。

---

## 5. 当前范围与待补项

- 产品格目前仅显示“空闲”占位与选中态，**尚未展示通道实时阶段、电压/电流/温度读数**。
- 实机尚未接入运行层，悬浮窗和详情显示“无运行数据”；仿真时显示通道阶段。
- 悬浮窗与详情里的通道阶段是打开时的数据，打开后不会持续刷新。
- 待通道与模块绑定及实时数据流打通后，再在监控投影上叠加只读工况视图，并按视觉规范以颜色 + 文字/形状联合表达状态。

---

## 6. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~Monitor"
```
