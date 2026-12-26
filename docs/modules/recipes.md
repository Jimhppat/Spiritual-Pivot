# 老化测试配方与脚本装载设计

| 项 | 内容 |
|---|---|
| 状态 | 内核配方模型、`.burnin` JSON 格式编解码、目录增删改查、外部脚本装载、设置页默认配方目录、侧边栏“测试配方”页面与[内核功能积木和流程编排](steps.md)均已实现；配方还不能运行 |
| 日期 | 2026-12-26 |
| 技术栈 | .NET 10 / C# 14 / `System.Text.Json` / Avalonia 12 |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 模块定位与边界

老化测试配方描述**被测产品与对应测试配方**，与描述固定机台结构的项目库 `<项目名>.db` 彻底解耦：不同产品在同一台老化柜上测试时，直接切换或装载独立的 `.burnin` 脚本文件，不改动项目拓扑与总线配置。

- **管什么**：配方领域模型（`BurnInRecipe`）、步骤编排的保存、`.burnin` JSON 脚本解析与严格结构校验、配方目录增删改查、从任意外部路径装载 `.burnin` 脚本、默认配方目录设置与桌面管理页。
- **不管什么**：物理拓扑与控制组（见 [topology.md](topology.md)）、内核功能目录与流程校验规则（见 [steps.md](steps.md)）、时间和参数、硬件通道运行与下发（当前尚未挂载到控制组或运行层）。

```mermaid
flowchart LR
    UI["Desktop (测试配方页 / 新建编辑弹窗 / 设置配方目录)"]
    Port["Application (IBurnInRecipeStore / RecipeDocument)"]
    Kernel["Kernel (BurnInRecipe: 纯领域模型)"]
    Store["Persistence (BurnInRecipeStore + BurnInRecipeFormat)"]

    UI --> Port
    Port --> Kernel
    Store --> Port
    Store --> Kernel
```

---

## 2. 内核模型与分层约束

- **`BurnInRecipe`（`SpiritualPivot.Kernel.Recipes`）**：
  - 包含 `Name`（配方名称）、`ProductName`（产品名称）和 `Plan`（步骤编排，没有编辑时为空）。
  - `Plan` 的顺序、成对与互斥规则对照内核内置功能目录检查，见 [steps.md](steps.md#3-内核校验规则)；内核模型本身不拦。
  - 自动去除首尾空白；禁止空串、纯空白、换行或控制字符，单字段最长 `128` 个字符。
  - 允许包含 `/`、`:` 等业务常用符号（如 `12V/2.5A 常温老化`），不与磁盘文件名限制耦合。
  - 零 IO、零序列化依赖，文件路径等存储元数据仅保存在 `Application` 层的 `RecipeDocument(FilePath, Recipe, UpdatedAt)` 中。

---

## 3. `.burnin` 脚本文件格式

配方文件统一采用 `.burnin` 后缀，内部为 UTF-8 JSON。没有步骤的配方写成版本 1，只有前三个字段，旧程序也能打开；有步骤的写成版本 2：

```json
{
  "version": 2,
  "name": "12V/2.5A 常温老化",
  "productName": "SP-Power-01",
  "steps": [
    { "function": "power" },
    {
      "repeat": 5,
      "items": [
        { "function": "load" },
        { "function": "reset" },
        { "function": "load", "end": true }
      ]
    },
    { "function": "power", "end": true }
  ]
}
```

- 有 `repeat` 的是循环，其余是步骤。
- `function` 是[内核内置功能目录](steps.md#2-内核内置功能目录)中的稳定功能码（如 `power`、`load`、`charge`）。成对功能的后一半加 `"end": true`，不写表示前一半或单步功能。
- 步骤字段严格限定为 `function` 与可选 `end`，拒绝未知字段与空/控制字符功能码。

### 读写与兼容规则
- **手写友好**：写出时保持缩进且中文与 `/` 原样可读；读取时兼容 UTF-8 BOM（如 Windows 记事本保存）、`//` 与 `/* */` 注释以及尾随逗号。
- **严格校验（Fail-Fast）**：
  - 根节点必须为 JSON 对象，各字段除 `end` 外均为必填，且不允许重复。
  - 出现任何未知字段立即报错拦截，避免手写脚本拼错字段名被静默忽略。
  - 遇到高于 `2` 的版本明确提示升级软件；非 UTF-8 编码（如 UTF-16）或单文件超过 `4 MB` 直接拒绝；JSON 语法错误报出具体行号。
- **文件名与配方名解耦**：新建配方时指定 `.burnin` 文件名（拦截路径分隔符与系统保留名，且禁止覆盖已有同名文件）；编辑保存时原子覆盖原文件，不自动重命名磁盘文件。
- **并发与原子落盘**：读取使用共享只读句柄（外部编辑器打开查看时仍可装载）；写入采用同目录 `.tmp` 临时文件刷盘后原子替换。

---

## 4. 桌面端交互与黑匣子记录

- **默认配方目录**：默认位于 `文档\Spiritual Pivot\Recipes`，可在“设置”窗口中查看、更换或恢复默认；尚未创建时首次新建配方自动建目录。
- **侧边栏“测试配方”页**：无需先打开项目即可使用。
  - 支持新建、双击或按钮打开[流程编辑页](steps.md#4-编辑页搭积木流程编辑器)、确认后删除、刷新目录以及按配方名/产品名/文件名即时搜索。
  - 点击“装载脚本…”可校验并装载配方目录以外的任意 `.burnin` 文件，在列表中直接查看完整路径并原地编辑保存。
  - 目录中若有手写损坏的 `.burnin` 文件，在列表顶部单独列出文件名与错误原因，不拖垮其他正常配方。
- **日志与黑匣子**：新建、修改、删除、装载与装载失败分别记录 `Recipe.Created`、`Recipe.Updated`、`Recipe.Deleted`、`Recipe.Loaded` 与 `Recipe.LoadFailed` 事件。

### 编辑和保存

- 新建配方后直接进入[流程编辑页](steps.md#4-编辑页搭积木流程编辑器)，也可以从列表打开。配方名称和产品名称也在这里修改。
- 步骤有问题时不能保存。没有步骤时，可以只保存名称。
- 离开编辑页或关闭程序时，有未保存的修改会询问。切换到其他页面不丢失正在编辑的内容。
- 保存时发现文件被其他程序改过，先确认再覆盖。

---

## 5. 当前范围

- 配方暂未挂载至控制组、控制台或通道运行层，不能运行，功能也还没有和模块对应起来。
- 配方中没有时间、参数和合格范围。

---

## 6. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~BurnInRecipeTests|FullyQualifiedName~Tests.Steps|FullyQualifiedName~KernelBoundaryTests"
```
