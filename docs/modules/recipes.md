# 老化测试配方与脚本装载设计

| 项 | 内容 |
|---|---|
| 状态 | 机种配方模型（`FlowId` + 纯硬件模块参数包 `ParameterPacks` + 独立步骤时长 `StepTimings` + 运行时序 `Stages`）、`.burnin` JSON（v1/v2）编解码、目录增删改查、外部脚本装载、设置页默认配方目录、侧边栏“测试配方”页面、**参数编辑器 / 时序编辑器**彻底解耦双区界面与多阶段运行时间轴均已实现；配合独立[测试流程配置](steps.md)使用；配方还不能运行 |
| 日期 | 2026-12-26 |
| 技术栈 | .NET 10 / C# 14 / `System.Text.Json` / Avalonia 12 |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 模块定位与边界

老化测试配方描述**被测产品（机种）引用的测试流程、可复用命名参数包及按阶段拼接的运行时序**，与描述机台结构的项目库 `<项目名>.db` 及独立测试流程 `.flow` 彻底解耦：

- **参数编辑器（Parameter Packs · 纯硬件模块参数）**：只展示并编辑绑定测试流程中的硬件模块步骤（`power` 电源、`load` 电子负载），把电压/限流/负载模式与上下限打包命名为 `参数1`、`参数2` 等独立参数包，不含任何时间输入，支持新建、复制、改名与引用删除保护。
- **时序编辑器（StepTimings + 嵌套循环排程 + 外部总时长 · 全部时间参数）**：统一收口全部时间参数——左侧编排时序树（支持单个阶段设定 `×N` 重复次数、按住 `Shift` 连选多段打包为可嵌套循环容器、以及设置可选外部`总时长`使时序跑完后自动回到第一项循环直至时间耗尽并按边界截断），右侧当绑定流程包含 `wait` 步骤时独立配置各步骤时长（`StepTimings`）；顶部常驻**运行时间轴**实时汇总总时长、单轮时长与各轨道参数摘要。
- **不管什么**：物理拓扑与控制组（见 [topology.md](topology.md)）、独立测试流程的步骤编排与 `.flow` 存储（见 [steps.md](steps.md)）、硬件通道运行与下发（当前尚未挂载到控制组或运行层）。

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
  - `ParameterPacks`（`IReadOnlyList<RecipeParameterPack>`）：每个参数包携带唯一 UUID `Id`、非空唯一名称 `Name`（≤ 64 字）及仅按 `ModuleParameterSteps()` 索引的硬件模块 `StepParams`。
  - `StepTimings`（`IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>`）：仅按 `TimingSteps()` 索引的流程时间步骤时长配置，独立于参数包。
  - `Stages`（`IReadOnlyList<RecipeScheduleItem>`）：树形时序列表，包含 `RecipeStage(PackId, Duration, Unit, RepeatCount)`（单段重复次数默认 `1`）与可嵌套的 `RecipeStageLoop(Count, Items)`（最大深度 `10`）。
  - `TotalDuration`（`RecipeDuration?`）：可选外部总测试时长；未设置时按单轮总时长跑完结束，设置后按轮回绕直至耗尽并在末尾精确截断（`IsClipped = true`）。
- **`RecipeParameterAnalysis`（严格双线边界与循环校验）**：
  - 边界隔离：严格拦截将时间步骤（`wait`）写入 `ParameterPacks`、或将模块步骤（`power`/`load`）写入 `StepTimings` 的错位配置。
  - 参数与时序校验：参数包名称非空唯一（不区分大小写）；设定值、上限与时长须为有限正数（`> 0`），电压/电流下限须为有限非负数（`>= 0`），同组满足 `下限 <= 上限`；单段与循环次数须为正整数、循环不能为空且嵌套不超过 `10` 层；设置外部 `TotalDuration` 时必须存在至少一个有效正时长时序阶段，且换算与累加不得溢出。
  - 绑定流程缺失时标记 `IsFlowMissing` 并拦截保存；流程删步骤导致任一参数包或 `StepTimings` 残留失效 `StepId` 时统一汇入 `OrphanStepIds`，支持一键清理。
- **`RecipeTimeline`（多阶段回绕与有界展开投影）**：第一遍 $O(\text{AST})$ 计算精确单轮时长与总时长，第二遍在上限（默认 500 段）内展开单段重复、嵌套循环及外部总时长回绕截断（超限时标记 `IsTruncated` 并保留精确总时长），在 `电源`/`电子负载` 轨道上展示各阶段参数摘要。

---

## 3. `.burnin` 脚本文件格式

配方文件统一采用 `.burnin` 后缀，内部为 UTF-8 JSON：
- 未绑定测试流程写成 **版本 1**（向后兼容旧版空配方）；
- 绑定测试流程（`flowId`）及可选 `parameterPacks`、`stepTimings`、`totalDuration`、`stages`（向后兼容不含 `totalDuration`/`repeat`/`items` 的既有 v2 文件）写成 **版本 2**：

```json
{
  "version": 2,
  "name": "12V/24V 多阶段老化",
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
  "stepTimings": {
    "01950000-0000-7000-8000-000000000015": { "duration": 30, "unit": "s" }
  },
  "totalDuration": { "duration": 4, "unit": "h" },
  "stages": [
    { "packId": "01950000-0000-7000-8000-000000000101", "duration": 10, "unit": "min", "repeat": 5 },
    {
      "repeat": 2,
      "items": [
        { "packId": "01950000-0000-7000-8000-000000000102", "duration": 20, "unit": "min" },
        { "packId": "01950000-0000-7000-8000-000000000101", "duration": 15, "unit": "min" }
      ]
    }
  ]
}
```

- **严格校验（Fail-Fast）**：兼容 UTF-8 BOM、`//` 与 `/* */` 注释及尾随逗号；拒绝任何未知字段（含旧根节点 `stepParams`/`steps`/`sealed`/`expose`）、重复字段、重复参数包 UUID、非法时长或高于 `2` 的版本；原子临时文件落盘。

---

## 4. 桌面端交互与黑匣子记录

- **默认目录**：配方默认位于 `文档\Spiritual Pivot\Recipes`，测试流程默认位于其子目录 `Flows`，可在“设置”窗口统一调整。
- **侧边栏“测试配方”页**：列表展示配方名称、产品名称、绑定测试流程名、文件与修改时间；编辑页顶部常驻**运行时间轴**与**参数编辑器 / 时序编辑器**双区切换栏。
- **离开与并发保护**：离开编辑页或关闭程序前若有未保存修改会询问；保存前检查文件外部修改冲突。
- **日志与黑匣子**：记录 `Recipe.Created`、`Recipe.Updated`、`Recipe.Deleted`、`Recipe.Loaded`、`Recipe.LoadFailed` 与 `Flow.Created`、`Flow.Updated`、`Flow.Deleted`。

---

## 5. 当前范围

- 配方暂未挂载至控制组、控制台或通道运行层，不能运行，功能也还没有和模块对应起来。

---

## 6. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~BurnInRecipeTests|FullyQualifiedName~Tests.Steps|FullyQualifiedName~KernelBoundaryTests"
```
