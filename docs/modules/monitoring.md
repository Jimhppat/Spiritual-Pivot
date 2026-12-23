# 产品监控与自适应看板设计

| 项 | 内容 |
|---|---|
| 状态 | 监控投影、自适应排版计算、柜体胶囊滑块与监控看板已实现；产品格当前为“空闲”占位，实时工况待接入 |
| 日期 | 2026-12-22 |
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
- **视觉与反馈**：遵循 [UI 视觉规范](../ui/visual-style.md) 工业新野兽派基准（黑底荧光黄层号、悬停荧光黄、选中信号橙）。

---

## 4. 当前范围与待补项

- 产品格目前仅显示“空闲”占位与选中态，**尚未展示通道实时阶段、电压/电流/温度读数或绑定条码**。
- 待通道与模块绑定及实时数据流打通后，再在监控投影上叠加只读工况视图，并按视觉规范以颜色 + 文字/形状联合表达状态。

---

## 5. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~MonitorProjectionAndLayoutTests"
```
