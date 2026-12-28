# 测试流程配置与参数契约设计

| 项 | 内容 |
|---|---|
| 状态 | 内核内置功能目录（电源 / 电子负载 / PLC / 流程控制）、独立可复用测试流程模型（`TestFlow`，含可选指令间固定延时 `wait` 与单顶层工作驻留锚点 `hold`）与 `.flow` v1 持久化、流程编排页（`测试流程`）、源/载模块参数契约及多轨运行时间轴投影（`FlowTimeline`）均已实现；新增与维护指引见[流程功能库维护指南](flow-function-maintenance.md)；通道映射对接与运行执行待后续接入 |
| 日期 | 2026-12-26 |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 职责拆解：测试流程 vs 测试配方

- **测试流程（`.flow`，独立配置）**：由工艺师在侧边栏**“测试流程”**页搭积木编排并单独保存（默认存放于 `<配方目录>\Flows\*.flow`），定义流程名称、步骤顺序、嵌套循环、每个步骤的稳定 UUID（`StepId`）、可选的指令间`延时`（`wait`，支持 `ms`/`s` 默认 `500 ms`）以及至多一个顶层`保持运行`（`hold`）锚点，不绑定具体机种或源/载设定值，可被任意多个测试配方复用；流程控制节点对产线只读。
- **测试配方（`.burnin`，纯模块参数包 + 串行时序组）**：在侧边栏**“测试配方”**页维护（见 [recipes.md](recipes.md)），绑定某一条 `TestFlow`（`flowId`），在**参数编辑器**中按 `StepPlan.ParameterSteps()` 仅配置电源/负载模块参数并打包命名（如 `参数1`、`参数2`），在**时序编辑器**中编排串行时序组（`ScheduleGroups`）与配方总时长，流程固定延时仅只读展示。

这里只管“功能先后、循环、稳定步骤标识、源/载/时间参数契约与多轨时间轴投影”。通道映射与硬件下发不在此阶段。

---

## 2. 内核内置功能目录与步骤参数契约

| 分类 | 功能码 | 种类 | 显示名称 | 参数归属与字段 |
|---|---|---|---|---|
| 电源 | `power` | 成对 | 上电 / 下电 | 配方参数包按 `StepId` 填写：`voltage`（输出电压，`V`，> 0）、`currentLimit`（限流，`A`，> 0）、`voltageMin`/`voltageMax`（电压下限 >= 0 / 上限 > 0，`V`）、`currentMin`/`currentMax`（电流下限 >= 0 / 上限 > 0，`A`） |
| 电子负载 | `load` | 成对 | 拉载 / 卸载 | 配方参数包按 `StepId` 填写：`mode`（`CC`/`CV`/`CP`/`CR`/`LED`）、`value`（设定值，> 0，单位随模式动态切换）、`voltageMin`/`voltageMax`、`currentMin`/`currentMax` |
| PLC | `plc` | 成对 | 吸合 / 断开 | 无配方设定参数；每个 PLC 步骤在 `.flow` 中选择一种内置接触器类型（`main_power` 主电源接触器、`load_output` 负载输出接触器、`input_switch` 输入切换接触器、`auxiliary` 辅助接触器，默认 `main_power`），保持硬件地址无关；在控制台为控制组选择配方时由 `GroupRecipePlanner` 按类型自动解析为本组接触器点位，见 [device-access.md](device-access.md) |
| 流程控制 | `wait` | 单步（可选） | 延时 | **测试流程直接持有**（`PlanStep.Delay`，对产线只读，不在 `StepParameters.Of` 模块参数目录中）：`duration`（时长，> 0，默认 `500`）、`unit`（`ms` 毫秒 / `s` 秒，兼容旧文件 `min`/`h` 与省略默认 `s`） |
| 流程控制 | `hold` | 单步（顶层至多 1 个） | 保持运行 | **不写固定时长**（`StepPlan.SplitPhases()` 据此将流程拆分为启动段 → 保持运行 → 收尾段），运行时维持当前开启的源/载工作态直至测试配方当前时序段计时结束 |

- `下电`、`卸载` 与 `PLC`（`吸合 / 断开`）不携带配方参数；`延时`（`wait`）负责指令间防拥堵/稳态等待，`保持运行`（`hold`）锚定主工作态驻留与配方时序计时归属（两者均可选，按需插入）。
- 新增或维护内置流程功能的完整步骤与边界护栏见 [流程功能库维护指南](flow-function-maintenance.md)。
- 提供结构容器 `PlanLoop`（循环 N 次，可嵌套，最多 10 层）。
- 参数契约定义在 [StepParameters](../../src/SpiritualPivot.Kernel/Steps/StepParameters.cs)，多轨时间轴计算在 [FlowTimeline](../../src/SpiritualPivot.Kernel/Steps/FlowTimeline.cs)，跨配方校验在 [RecipeParameterAnalysis](../../src/SpiritualPivot.Kernel/Recipes/RecipeParameterAnalysis.cs)。

---

## 3. 内核校验与 `.flow` 文件格式

### 3.1 流程结构校验（[StepPlanAnalysis](../../src/SpiritualPivot.Kernel/Steps/StepPlanAnalysis.cs)）

- **步骤标识唯一**：每个 `PlanStep` 必须具备非空且唯一的 `StepId`（复制步骤时自动生成新 UUID v7）。
- **成对开闭与 PLC 按类型独立配对**：做了前一半必须有后一半；没有前一半不能做后一半；未闭合前不能重复开启。不同成对功能可自由交叉；`plc` 步骤按 `PairKey = "plc:<接触器类型>"` 独立校验与配对，不同类型接触器可同时吸合并交错开闭。非 `plc` 步骤禁止携带 `contactor` 字段，未知接触器类型报错。
- **循环闭合**：`repeat > 1` 的循环走完一遍后必须回到进入前的开启状态；`repeat == 1` 不要求。
- **步骤延时与保持运行校验**：`wait` 步骤必须填写有限正数延时与合法单位（`ms`/`s`，兼容旧版 `min`/`h`）且换算不溢出；`power`/`load`/`hold` 步骤不允许携带 `Delay`；`hold` 至多出现 1 个且只能在流程顶层（禁止放入循环内），不含 `wait`/`hold` 的流程同样合法。
- **多轨时间轴投影（[FlowTimeline](../../src/SpiritualPivot.Kernel/Steps/FlowTimeline.cs)）**：直接读取 `PlanStep.Delay`，第一遍按 AST 结构 $O(N)$ 乘法累加各嵌套循环计算精确总时长（溢出自动置 `IsOverflow`）；第二遍在有界上限（默认 500 段）内展开 `时间` 行与各成对功能轨道区间。

### 3.2 `.flow` 文件格式（v1）

```json
{
  "version": 1,
  "id": "01950000-0000-7000-8000-000000000001",
  "name": "标准上下电拉载",
  "steps": [
    { "id": "01950000-0000-7000-8000-000000000010", "function": "plc", "contactor": "load_output" },
    { "id": "01950000-0000-7000-8000-000000000011", "function": "power" },
    {
      "repeat": 5,
      "items": [
        { "id": "01950000-0000-7000-8000-000000000012", "function": "load" },
        { "id": "01950000-0000-7000-8000-000000000015", "function": "wait", "duration": 500, "unit": "ms" },
        { "id": "01950000-0000-7000-8000-000000000013", "function": "load", "end": true }
      ]
    },
    { "id": "01950000-0000-7000-8000-000000000016", "function": "hold" },
    { "id": "01950000-0000-7000-8000-000000000014", "function": "power", "end": true },
    { "id": "01950000-0000-7000-8000-000000000017", "function": "plc", "end": true, "contactor": "load_output" }
  ]
}
```

- 严格 JSON 校验：拒绝未知字段（如 `params`/`sealed`）、重复字段、非法 UUID、未知 `contactor` 类型（或非 `plc` 步骤携带 `contactor`）及高于 `1` 的版本；默认 `main_power` 写出时省略 `contactor` 字段，完全向后兼容既有 `.flow` v1 文件。
- 删除保护：当某测试流程正被一个或多个测试配方引用时，禁止删除并列出引用配方名称。

---

## 4. 桌面端页面：测试流程

- 侧边栏**“测试流程”**页提供流程列表（名称、步骤/参数项概览、文件名、修改时间）、搜索、新建、编辑、删除与损坏文件隔离展示。
- 编辑页左侧为可视化流程画布（硬框步骤卡片、PLC 卡片内联接触器类型下拉选择、带计时图标的`延时`卡片内联 `ms`/`s` 时长编辑、带左侧信号橙强调条的`保持运行`工作驻留卡片、嵌套循环框、右侧对齐 `StepLaneView` 按功能/接触器类型分列成对竖线、拖拽落点与跨循环移动），右侧为按模块分类的只读内核积木栏（`电源`、`电子负载`、`PLC`、`流程控制`）。
- 离开编辑页或关闭窗口前，若有未保存修改会询问保存；保存前检查磁盘外部修改冲突。

---

## 5. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~Tests.Steps|FullyQualifiedName~BurnInRecipeTests|FullyQualifiedName~KernelBoundaryTests"
```
