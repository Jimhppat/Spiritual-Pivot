# 老化测试配方与脚本装载设计

| 项 | 内容 |
|---|---|
| 状态 | 机种配方模型（`FlowId` + 纯硬件模块参数包 `ParameterPacks` + 串行时序组 `ScheduleGroups` + 可选外层总时长 `TotalDuration`）、`.burnin` JSON（v1/v3 写出，向后兼容读取 v1/v2）、目录增删改查、外部脚本装载、设置页默认配方目录、侧边栏“测试配方”页面、**参数编辑器 / 时序编辑器**双区界面与含时序组轨道的运行时间轴均已实现；配合独立[测试流程配置](steps.md)使用；配方可以在[仿真里运行自检和老化](group-run.md)，还不能在实机运行 |
| 日期 | 2026-12-26 |
| 技术栈 | .NET 10 / C# 14 / `System.Text.Json` / Avalonia 12 |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 模块定位与边界

老化测试配方描述**被测产品（机种）引用的测试流程、可复用命名参数包及按阶段拼接的运行时序**，与描述机台结构的项目库 `<项目名>.db` 及独立测试流程 `.flow` 彻底解耦：

- **参数编辑器（Parameter Packs · 纯硬件模块参数）**：只展示并编辑绑定测试流程中的硬件模块步骤（`power` 电源、`load` 电子负载），把电压/限流/负载模式与上下限打包命名为 `参数1`、`参数2` 等独立参数包，不含任何时间输入；右侧只读流程预览同步显示流程指令间固定延时（如 `延时 · 500ms`）与工作驻留锚点（`保持运行 · 按时序计时`），支持新建、复制、改名与跨组引用删除保护。
- **时序编辑器（串行时序组 + 组内循环排程 + 组/配方总时长）**：左侧管理有序**时序组**（新建、复制、上移、下移、删除，组间严格串行屏障——上一组全部完成才进入下一组），右侧配置选中组的名称、可选**组总时长**以及组内时序树（单段 `×N` 重复、Shift 连选多段嵌套循环），顶部配置可选**配方总时长**（所有时序组跑完一大轮后自动回卷到组 1 直至耗尽并精确截断）；顶部常驻**无滚动条全景运行时间轴**（按“时序组 → 时序 → 模块轨道”一屏总览全局），点击即可打开独立可缩放的**运行时间轴详情窗体**（`TimelineDetailWindow`），支持点击时间轴节点或左侧节点列表双向同步定位、查看未截断的完整模块参数与绑定流程按启动/驻留/收尾拆分的执行动作，并随编辑实时刷新。
- **不管什么**：物理拓扑与控制组（见 [topology.md](topology.md)）、独立测试流程的步骤编排与 `.flow` 存储（见 [steps.md](steps.md)）、硬件通道下发与定时执行（控制台只记录控制组选了哪个配方，见 [device-access.md](device-access.md)，实机执行尚未接入）。

```mermaid
flowchart LR
    UI["Desktop (测试配方页 / 参数编辑器 + 时序编辑器 + 运行时间轴)"]
    Port["Application (IBurnInRecipeStore / ITestFlowStore)"]
    Kernel["Kernel (BurnInRecipe + RecipeParameterAnalysis + RecipeTimeline)"]
    Store["Persistence (BurnInRecipeStore + TestFlowStore)"]

    UI --> Port
    Port --> Kernel
    Store --> Port
    Store --> Kernel
```

---

## 2. 内核模型与校验规则

- **`BurnInRecipe`（`SpiritualPivot.Kernel.Recipes`）**：
  - `Name`（配方名称）、`ProductName`（产品名称）、`FlowId`（绑定测试流程 UUID，未绑定为空）。
  - `ParameterPacks`（`IReadOnlyList<RecipeParameterPack>`）：每个参数包携带唯一 UUID `Id`、非空唯一名称 `Name`（≤ 64 字）及仅按 `StepPlan.ParameterSteps()` 索引的硬件模块 `StepParams`。
  - `ScheduleGroups`（`IReadOnlyList<RecipeScheduleGroup>`）：有序串行时序组列表，每组携带唯一 UUID `Id`、非空唯一名称 `Name`（≤ 64 字）、非空树形 `Items`（`RecipeStage(PackId, Duration, Unit, RepeatCount)` 与可嵌套 `RecipeStageLoop(Count, Items)`，最大深度 `10`）以及可选组总时长 `TotalDuration`。
  - `TotalDuration`（`RecipeDuration?`）：可选外层配方总时长；未设置时依次串行跑完各时序组即结束，设置后按完整组序列回绕直至耗尽并在末尾精确截断（`IsClipped = true`）。
- **`RecipeParameterAnalysis`（严格边界、时序组与总时长校验）**：
  - 边界隔离：严格拦截将流程时间步骤（`wait`）写入 `ParameterPacks` 的错位配置（步骤延时由 `.flow` 定义，对产线只读）。
  - 参数与时序组校验：参数包与时序组名称均须非空唯一（不区分大小写）；设定值、上限与时长须为有限正数（`> 0`），电压/电流下限须为有限非负数（`>= 0`），同组满足 `下限 <= 上限`；每个时序组至少包含一个有效阶段，单段与循环次数须为正整数且嵌套不超过 `10` 层；设置组总时长或外层配方总时长时对应有效周期须大于 `0`，且换算与累加不得溢出。
  - 绑定流程缺失时标记 `IsFlowMissing` 并拦截保存；流程删步骤导致任一参数包残留失效 `StepId` 时统一汇入 `OrphanStepIds`，支持一键清理。
- **`RecipeTimeline`（串行时序组与有界展开投影）**：第一遍 $O(\text{AST})$ 计算各组有效时长、单大轮总时长及流程固定延时 `FlowStepDurationSeconds`，第二遍在上限（默认 500 段）内严格按组序展开（支持组内总时长回绕截断与外层配方总时长跨组回绕截断），同时输出 `Groups`、`Stages` 与 `电源`/`电子负载`/`PLC` 轨道。

---

## 3. `.burnin` 脚本文件格式

配方文件统一采用 `.burnin` 后缀，内部为 UTF-8 JSON：
- 未绑定测试流程写成 **版本 1**（向后兼容旧版空配方）；
- 兼容读取历史 **版本 2**（将非空 `stages` 自动装入默认 `时序组 1`，校验并忽略历史 `stepTimings`）；
- 绑定测试流程（`flowId`）及可选 `parameterPacks`、`totalDuration`、`scheduleGroups` 写成 **版本 3**：

```json
{
  "version": 3,
  "name": "12V/24V 多组串行老化",
  "productName": "SP-Power-01",
  "flowId": "01950000-0000-7000-8000-000000000001",
  "parameterPacks": [
    {
      "id": "01950000-0000-7000-8000-000000000101",
      "name": "参数1",
      "stepParams": {
        "01950000-0000-7000-8000-000000000011": {
          "voltage": 12,
          "currentLimit": 5,
          "voltageMin": 11,
          "voltageMax": 13,
          "currentMin": 0,
          "currentMax": 6
        }
      }
    },
    {
      "id": "01950000-0000-7000-8000-000000000102",
      "name": "参数2",
      "stepParams": {
        "01950000-0000-7000-8000-000000000011": {
          "voltage": 24,
          "currentLimit": 8
        }
      }
    }
  ],
  "totalDuration": { "duration": 4, "unit": "h" },
  "scheduleGroups": [
    {
      "id": "01950000-0000-7000-8000-000000000201",
      "name": "预热组",
      "items": [
        { "packId": "01950000-0000-7000-8000-000000000101", "duration": 10, "unit": "min", "repeat": 2 }
      ]
    },
    {
      "id": "01950000-0000-7000-8000-000000000202",
      "name": "主老化组",
      "totalDuration": { "duration": 60, "unit": "min" },
      "items": [
        {
          "repeat": 2,
          "items": [
            { "packId": "01950000-0000-7000-8000-000000000102", "duration": 20, "unit": "min" },
            { "packId": "01950000-0000-7000-8000-000000000101", "duration": 15, "unit": "min" }
          ]
        }
      ]
    }
  ]
}
```

- **严格校验（Fail-Fast）**：兼容 UTF-8 BOM、`//` 与 `/* */` 注释及尾随逗号；v3 严格拒绝未知字段（含 `stepTimings`/`stages`/`stepParams`/`steps`/`sealed`/`expose`）、重复字段、重复参数包或时序组 UUID、空组、非法时长或高于 `3` 的版本；原子临时文件落盘。

---

## 4. 桌面端交互与黑匣子记录

- **默认目录**：配方默认位于 `文档\Spiritual Pivot\Recipes`，测试流程默认位于其子目录 `Flows`，可在“设置”窗口统一调整。
- **侧边栏“测试配方”页**：列表展示配方名称、产品名称、绑定测试流程名、文件与修改时间；编辑页顶部常驻**运行时间轴**与**参数编辑器 / 时序编辑器**双区切换栏。
- **离开与并发保护**：离开编辑页或关闭程序前若有未保存修改会询问；保存前检查文件外部修改冲突。
- **日志与黑匣子**：记录 `Recipe.Created`、`Recipe.Updated`、`Recipe.Deleted`、`Recipe.Loaded`、`Recipe.LoadFailed` 与 `Flow.Created`、`Flow.Updated`、`Flow.Deleted`。

---

## 5. 当前范围

- 控制台已支持为控制组选择测试配方，选择时不做校验。按排程引用的参数包核对电源/负载通道映射与 `FunctionMode`、解析本组 PLC 接触器与源/载硬件路由已实现（见 [device-access.md](device-access.md)），但还没有接到界面；实机 PLC/电源/负载定时下发与通道运行层装配仍待后续接入。

---

## 6. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~BurnInRecipeTests|FullyQualifiedName~Tests.Steps|FullyQualifiedName~KernelBoundaryTests"
```
