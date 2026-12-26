# 内核功能积木与流程编排设计

| 项 | 内容 |
|---|---|
| 状态 | 内核内置功能目录、成对与互斥校验、搭积木可视化流程编辑器与 `.burnin` v2 保存已实现；时间、参数、通道映射对接与运行待后续接入 |
| 日期 | 2026-12-26 |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 设计定位

流程编辑器使用的全部功能积木均由内核 [FlowFunctions](../../src/SpiritualPivot.Kernel/Steps/FlowFunctions.cs) 统一定义和持有，界面只读展示，不允许用户自建、改名或删除功能。新增真实功能时在内核注册，积木栏自动出现。

这里只管“用哪些内核功能、按什么先后顺序、如何循环”。时间、电压/电流/温度参数、合格判定、通道映射与执行下发均不在此阶段。

---

## 2. 内核内置功能目录

| 功能码 | 种类 | 显示名称 | 互斥规则 | 对应模块 |
|---|---|---|---|---|
| `power` | 成对 | 开机 / 关机 | 无 | `StartStop` |
| `dc_supply` | 成对 | 直流供电 / 断开供电 | 无 | `ChannelFunction.DcSupply` |
| `load` | 成对 | 拉载 / 卸载 | 无 | `ChannelFunction.Load` |
| `charge` | 成对 | 开始充电 / 停止充电 | 与 `discharge` 互斥 | `ChannelFunction.Charge` |
| `discharge` | 成对 | 开始放电 / 停止放电 | 与 `charge` 互斥 | `ChannelFunction.Discharge` |
| `reset` | 单个 | 复位 | 无 | `Reset` |
| `zone_temperature` | 单个 | 温区设定 | 无 | `ZoneTemperature` |

- 此外提供结构容器 `PlanLoop`（循环 N 次，可嵌套，最多 10 层）。
- 配方文件按稳定功能码引用，见 [recipes.md](recipes.md#3-burnin-脚本文件格式)。

---

## 3. 内核校验规则

[StepPlanAnalysis](../../src/SpiritualPivot.Kernel/Steps/StepPlanAnalysis.cs) 直接对照 `FlowFunctions` 顺序走查整个流程，输出成对关系、各时刻开启状态与问题列表；界面积木栏按钮与拖拽校验共用 [FlowFunctions.CanInsert](../../src/SpiritualPivot.Kernel/Steps/FlowFunctions.cs)。

- **成对开闭**：做了前一半必须有后一半；没有前一半不能做后一半；后一半未做之前不能再次做前一半。
- **跨功能互斥**：`charge`（开始充电）与 `discharge`（开始放电）不能同时处于开启状态，开启其一时另一项禁止开启。其余不同成对功能可自由交叉（如先关机再卸载）。
- **单步功能**：单个功能可放在任意位置，次数不限；手写文件把单个功能标为 `"end": true` 会报错。
- **循环闭合**：执行超过一遍（`repeat > 1`）的循环，走完一遍后必须回到进入前的开启状态；只执行一遍的不要求。
- **未知功能码**：手写 `.burnin` 中出现内核不支持的功能码时，文件照常打开，编辑页在对应节点显示原始功能码与错误提示，删除后方可保存。

---

## 4. 编辑页（搭积木流程编辑器）

在“测试配方”中打开配方进入。左边是可视化流程画布，右边是只读内核积木栏。

**内核积木栏**

- 顶部可切换“插入位置”（选中后、选中前、开头、末尾），决定点击积木时的落点；拖拽时直接落到画布上的任意槽位。
- 成对功能为粗线相连的两个按钮，单步功能为一个按钮。点击按“插入位置”加一步，也可直接拖放到画布的起点、终点、步骤前后、循环内部或循环底边之后。
- 在当前目标位置因成对状态或充放电互斥不能放入的按钮自动置灰；拖到非法落点时拒绝放置。

**流程画布**

- 自上而下展示“开始”→ 硬框节点卡片 / 嵌套循环框 →“结束”，右侧为每个用到的成对功能保留对齐竖线；选中一步时，与它成对的一步和中间竖线一起标出。
- 拖动画布中的步骤、连选块或循环，可直接重排或跨循环移入/移出，悬停处以信号橙线标出落点；禁止把循环拖入自身或子循环，移空的循环自动删除。
- 问题直接显示在出错的节点或循环头上，随编排实时更新。
- “补全配对”补上缺少的后一半（后做的先补，缺在循环里的补在循环末尾）。
- 工具栏与快捷键支持：设为循环、取消循环、复制、上移（`Alt+↑`）、下移（`Alt+↓`）、删除（`Delete`）；按住 `Shift` 点击或按上下键可连选同层相邻项。

配方的保存、返回和文件规则见 [recipes.md](recipes.md)。

---

## 5. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~Tests.Steps|FullyQualifiedName~BurnInRecipeTests|FullyQualifiedName~KernelBoundaryTests"
```
