# 流程功能库维护指南

| 项 | 内容 |
|---|---|
| 适用范围 | 向测试流程编辑器新增、调整或下线内核内置功能（`FlowFunctions`），并明确与硬件动作库（`SpiritualPivot.Functions`）的职责边界 |
| 日期 | 2026-12-26 |
| 关联文档 | [测试流程配置](steps.md) · [测试配方设计](recipes.md) · [硬件动作功能库](functions.md) · [视觉规范](../ui/visual-style.md) |

---

## 1. 两套“功能库”的架构边界

项目里存在两层职责清晰分离的功能定义，维护前先确认改动落在哪一层：

| 层级 | 核心位置 | 管什么 | 不管什么 |
|---|---|---|---|
| **流程功能目录（声明式编排）** | `SpiritualPivot.Kernel.Steps.FlowFunctions`（`FlowFunctions.cs`） | 流程编辑器积木分类、成对开闭与循环校验、`.flow` 持久化、配方只读预览、运行时间轴轨道投影 | 设备型号、Modbus/串口报文、PLC 点位地址、真实硬件下发 |
| **硬件动作功能库（执行层动作）** | `SpiritualPivot.Functions`（`PointSwitch`、`LatchingSwitch`、`KeepAliveSwitch`、`PulseSwitch`、`StartStop`、`Reset`、`ZoneTemperature`） | 通过 `IPointAccess` 按项目[点位表](connectivity.md)读写并核对真实 PLC / 设备点位动作 | 流程编排 UI、`.flow` / `.burnin` 文件格式、时间轴渲染 |

> **关键结论**：在当前“流程编排 + 配方时序预览”阶段，新增无参成对开关功能（如 `PLC` 的 `吸合 / 断开`，支持按 `PlcContactorTypes` 区分接触器类型）**基本只需维护流程功能目录 + 时间轴配色 + 测试文档**；在控制组配置侧可通过 `PointRole` 区分不同接触器类型并由 `GroupRecipePlanner` 按类型解析，当后续接入真实测试执行层时，再由运行调度器把解析出的接触器命令交给 `PointSwitch`（如 `LatchingSwitch` 或 `StartStop`）经 `IPointAccess` 下发。

---

## 2. 注册到 `FlowFunctions.All` 后自动联动的全部能力

只要按约定把新功能注册到 [FlowFunctions.cs](../../src/SpiritualPivot.Kernel/Steps/FlowFunctions.cs) 的 `All` 列表中，以下能力会**零代码自动生效**：

1. **流程编辑器右侧积木栏**：`FlowEditorViewModel` 自动按 `Category` 分组渲染，并按 `IsPair` 决定渲染成对双钮或单步按钮。
2. **成对开闭与嵌套循环校验**：`StepPlanAnalysis` 按 `FlowFunctions.PairKey` 自动检查“未开不能关、已开不可重开、结尾必须闭合、`repeat > 1` 循环前后状态一致、禁止在非延时步骤上挂载 `StepDelay`”（`plc` 按接触器类型独立配对，不同类型可并行吸合）。
3. **画布配对竖线与补全配对**：`StepLaneView`（按 `FlowLane`）与 `FlowEditorViewModel.FillPairs()` 自动为新增成对功能（及不同 PLC 接触器类型）生成轨道列并支持一键补全闭合步骤。
4. **`.flow` v1 持久化**：`StepPlanFormat` / `TestFlowFormat` 按通用 `function` 功能码 + 可选 `end: true` + `plc` 可选 `contactor` 字段（默认 `main_power` 省略）读写，**无需升级 `.flow` 版本号**。
5. **配方只读预览与详情动作**：`FlowPreviewBuilder`（参数页预览）和 `TimelineDetailBuilder`（独立时间轴详情窗体 `FlowActions`）自动显示对应中文名称。
6. **多轨时间轴自动建轨**：只要流程用到新的成对功能，`FlowTimeline` 与 `RecipeTimeline.ExtractRails` 会自动生成对应轨道。
7. **无参功能自动免建参数卡片**：`StepPlan.ParameterSteps()` 依赖 `StepParameters.Of(...)`，未定义参数的功能不会在配方参数页出现空卡片，且误写参数会被 `StepParameters.Validate` / `RecipeParameterAnalysis` 严格拦截。

---

## 3. 按功能类型的维护检查清单

### 类型 A：无参数成对开关功能（例：`PLC` 的 `吸合 / 断开`）

1. **`src/SpiritualPivot.Kernel/Steps/FlowFunctions.cs`**：定义 `FlowFunction`（稳定小写英文 `Code`、分类 `Category`、开启名 `Name`、闭合名 `PairName`），插入 `All`（硬件设备类排在 `Wait` / `Hold` 等 `流程控制` 之前）。若需扩充 PLC 接触器类型，在 `PlcContactorTypes` 追加类型并同步 `Application/Devices/PointBindings.cs` 的 `PointRole` 映射与 `ControlPlanner` 解析。
2. **`src/SpiritualPivot.Desktop/Controls/FlowTimelineView.cs`**：在 `TrackFill(string functionCode)` 为新功能码（或带 `:` 前缀的分类轨道键如 `plc:*`）分配来自 `BrutalTheme` 的高对比度画刷（禁止回退成纯黑底 `BrutalTheme.Ink`，禁止借用总线连接状态色或斜纹警示画刷）。
3. **测试**：补充 `FlowFunctionsTests`、`StepPlanTests`、`StepEditorTests`、`StepPlanFormatTests`、`FlowTimelineTests`、`RecipeTimelineTests`、`TimelineDetailTests`。
4. **文档**：同步更新 `docs/modules/steps.md`、`docs/modules/recipes.md`、`docs/architecture/overview.md`。

### 类型 B：带配方参数的硬件模块功能（例：`电源` 上电、`电子负载` 拉载）

在完成 **类型 A** 全部步骤的基础上，额外修改：

1. **`src/SpiritualPivot.Kernel/Steps/StepParameters.cs`**：
   - 新增参数键常量与 `StepParamSpec[]` 定义，并在 `Of(functionCode, isEnd)` 返回开启步骤参数；
   - 若单位随模式联动，更新 `UnitOf`；
   - 在 `Validate` 补充组合规则（如设定值依赖模式、上下限关系）；
   - 在 `AppendSetpoints` / `FormatSummary` 补充紧凑摘要格式（同时供预览与时间轴轨道展示）。
2. **`src/SpiritualPivot.Kernel/Steps/FlowCapabilities.cs`**：补齐新功能码到 `ChannelFunction` 及参数模式码到 `FunctionMode` 的静态映射（如后续新增 `charge`/`discharge`），使控制组硬件路由编译与驱动模式门禁自动联动。
3. **`src/SpiritualPivot.Persistence/StepPlanFormat.cs`**：把新参数键加入 `ParamOrder` 保持 `.burnin` JSON 写出顺序稳定。
4. **`src/SpiritualPivot.Desktop/ViewModels/Steps/StepParamEdit.cs`**（仅需特殊联动时）：在 `FlowPreviewBuilder.SyncDynamicUnit` 补充动态单位切换逻辑；常规数值/选项参数与 4 项上下限由 `StepParamCard` 与 `TimelineDetailModel` 自动渲染。
5. **测试**：补充 `FlowCapabilitiesTests`、`GroupHardwareRouteTests`、`StepParametersTests`、`TestFlowAndRecipeEditorTests` 与 `BurnInRecipeTests` / `StepPlanFormatTests`。

### 类型 C：特殊单步流程控制功能（例：`延时` `wait`、`保持运行` `hold`）

1. **`FlowFunctions.cs`**：注册 `PairName = null` 的单步定义并新增判定方法（如 `IsTiming` / `IsHold`）。
2. **`StepPlan.cs` & `StepPlanAnalysis.cs`**：若需步骤自有元数据或放置约束（如顶层唯一、禁止入循环），补充模型字段与专用校验。
3. **`StepPlanFormat.cs`**：若步骤在 `.flow` 中有额外 JSON 字段，按 fail-fast 原则读写并确保兼容旧 `.flow` v1 文件。
4. **`Desktop/ViewModels/Steps/`（零 `Avalonia.*`）**：在 `PlanEdits.cs`、`FlowPositions.cs`、`FlowEditorViewModel.cs` 补齐插入、拖拽、复制、设为循环护栏；在 `StepParamEdit.cs` 与 `TimelineDetailModel.cs` 补齐只读展示文案。
5. **`Desktop/Controls/StepFlowRowFactory.cs`**：按工业新野兽派 v2.1 定制标签图标、强调条或内联控件（严禁添加常驻说明小字）。

---

## 4. 工程护栏与验证清单

- **功能码不可变**：已写入 `.flow` 的 `Code` 不得随意改名或复用；废弃功能应保留清晰报错提示而非静默忽略。
- **架构边界**：`SpiritualPivot.Kernel` 零外部依赖（`KernelBoundaryTests`）；`src/SpiritualPivot.Desktop/ViewModels/Steps/*.cs` 零 `Avalonia.*` 引用；`SpiritualPivot.Functions` 只依赖 `Application` 和 `Kernel`（`FunctionBoundaryTests`）。
- **代码体量与风格（`AGENTS.md`）**：单类 `<= 300` 行（硬上限 400）、单方法 `<= 50` 行、嵌套 `<= 3` 层、中文注释 `<= 30` 字；界面严守 [visual-style.md](../ui/visual-style.md) v2.1。
- **必跑验证命令**：

```powershell
dotnet build SpiritualPivot.slnx -c Release
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Tests.Steps|FullyQualifiedName~BurnInRecipeTests|FullyQualifiedName~KernelBoundaryTests"
dotnet test SpiritualPivot.slnx -c Release --no-build
```
