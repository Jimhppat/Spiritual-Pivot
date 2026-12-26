# 测试流程配置与参数契约设计

| 项 | 内容 |
|---|---|
| 状态 | 内核内置功能目录（电源 / 电子负载 / 时间）、独立可复用测试流程模型（`TestFlow`）与 `.flow` v1 持久化、流程编排页（`测试流程`）、源/载/时间参数契约及多轨运行时间轴投影（`FlowTimeline`）均已实现；通道映射对接与运行执行待后续接入 |
| 日期 | 2026-12-26 |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 职责拆解：测试流程 vs 测试配方

- **测试流程（`.flow`，独立配置）**：由工艺师在侧边栏**“测试流程”**页搭积木编排并单独保存（默认存放于 `<配方目录>\Flows\*.flow`），只定义流程名称、步骤顺序、嵌套循环与每个步骤的稳定 UUID（`StepId`），不绑定具体机种或参数值，可被任意多个测试配方复用。
- **测试配方（`.burnin`，纯模块参数包 + 全时间时序配置）**：在侧边栏**“测试配方”**页维护（见 [recipes.md](recipes.md)），绑定某一条 `TestFlow`（`flowId`），在**参数编辑器**中按 `StepPlan.ModuleParameterSteps()` 仅配置电源/负载模块参数并打包命名（如 `参数1`、`参数2`），在**时序编辑器**中统一配置流程时间步骤时长（`StepPlan.TimingSteps()` -> `StepTimings`）与多阶段排程（`Stages`），由顶部多轨时间轴实时汇总。

这里只管“功能先后、循环、稳定步骤标识、源/载/时间参数契约与多轨时间轴投影”。通道映射与硬件下发不在此阶段。

---

## 2. 内核内置功能目录与步骤参数契约

| 分类 | 功能码 | 种类 | 显示名称 | 开启步骤参数（`isEnd = false`，由测试配方按 `StepId` 填写） |
|---|---|---|---|---|
| 电源 | `power` | 成对 | 上电 / 下电 | `voltage`（输出电压，`V`，> 0）、`currentLimit`（限流，`A`，> 0）、`voltageMin`/`voltageMax`（电压下限 >= 0 / 上限 > 0，`V`）、`currentMin`/`currentMax`（电流下限 >= 0 / 上限 > 0，`A`） |
| 电子负载 | `load` | 成对 | 拉载 / 卸载 | `mode`（模式：`CC` 恒流 / `CV` 恒压 / `CP` 恒功率 / `CR` 恒阻 / `LED`）、`value`（设定值，> 0，单位随模式动态切换：`A`/`V`/`W`/`Ω`）、`voltageMin`/`voltageMax`（电压下限 >= 0 / 上限 > 0，`V`）、`currentMin`/`currentMax`（电流下限 >= 0 / 上限 > 0，`A`） |
| 时间 | `wait` | 单步 | 保持 / 延时 | `duration`（时长，> 0）、`unit`（单位：`s` 秒 / `min` 分钟 / `h` 小时，缺省按秒计算） |

- `下电` 与 `卸载` 不携带任何参数；`保持 / 延时`（`wait`）统一承载步骤间延时与系统运行保持时间——在当前已开启的电源/负载状态下推进运行时间轴。
- 提供结构容器 `PlanLoop`（循环 N 次，可嵌套，最多 10 层）。
- 参数契约定义在 [StepParameters](../../src/SpiritualPivot.Kernel/Steps/StepParameters.cs)，多轨时间轴计算在 [FlowTimeline](../../src/SpiritualPivot.Kernel/Steps/FlowTimeline.cs)，跨配方校验在 [RecipeParameterAnalysis](../../src/SpiritualPivot.Kernel/Recipes/RecipeParameterAnalysis.cs)。

---

## 3. 内核校验与 `.flow` 文件格式

### 3.1 流程结构校验（[StepPlanAnalysis](../../src/SpiritualPivot.Kernel/Steps/StepPlanAnalysis.cs)）

- **步骤标识唯一**：每个 `PlanStep` 必须具备非空且唯一的 `StepId`（复制步骤时自动生成新 UUID v7）。
- **成对开闭**：做了前一半必须有后一半；没有前一半不能做后一半；未闭合前不能重复开启。不同成对功能可自由交叉。
- **循环闭合**：`repeat > 1` 的循环走完一遍后必须回到进入前的开启状态；`repeat == 1` 不要求。
- **多轨时间轴投影（[FlowTimeline](../../src/SpiritualPivot.Kernel/Steps/FlowTimeline.cs)）**：第一遍按 AST 结构 $O(N)$ 乘法累加各嵌套循环计算精确总时长（溢出自动置 `IsOverflow`）；第二遍在有界上限（默认 500 段）内展开 `时间` 行与各成对功能轨道区间（超限时标记 `IsTruncated` 并保留精确总时长）。

### 3.2 `.flow` 文件格式（v1）

```json
{
  "version": 1,
  "id": "01950000-0000-7000-8000-000000000001",
  "name": "标准上下电拉载",
  "steps": [
    { "id": "01950000-0000-7000-8000-000000000011", "function": "power" },
    {
      "repeat": 5,
      "items": [
        { "id": "01950000-0000-7000-8000-000000000012", "function": "load" },
        { "id": "01950000-0000-7000-8000-000000000013", "function": "load", "end": true }
      ]
    },
    { "id": "01950000-0000-7000-8000-000000000014", "function": "power", "end": true }
  ]
}
```

- 严格 JSON 校验：拒绝未知字段（如 `params`/`sealed`）、重复字段、非法 UUID 及高于 `1` 的版本。
- 删除保护：当某测试流程正被一个或多个测试配方引用时，禁止删除并列出引用配方名称。

---

## 4. 桌面端页面：测试流程

- 侧边栏**“测试流程”**页提供流程列表（名称、步骤/参数项概览、文件名、修改时间）、搜索、新建、编辑、删除与损坏文件隔离展示。
- 编辑页左侧为可视化流程画布（硬框步骤卡片、嵌套循环框、右侧对齐 `StepLaneView` 成对竖线、拖拽落点与跨循环移动），右侧为按模块分类的只读内核积木栏（`电源`、`电子负载`、`时间`）。
- 离开编辑页或关闭窗口前，若有未保存修改会询问保存；保存前检查磁盘外部修改冲突。

---

## 5. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~Tests.Steps|FullyQualifiedName~BurnInRecipeTests|FullyQualifiedName~KernelBoundaryTests"
```
