# 老化测试配方与脚本装载设计

| 项 | 内容 |
|---|---|
| 状态 | 内核配方模型、`.burnin` JSON 格式编解码、目录增删改查、外部脚本装载、设置页默认配方目录与侧边栏“测试配方”页面均已实现 |
| 日期 | 2026-12-23 |
| 技术栈 | .NET 10 / C# 14 / `System.Text.Json` / Avalonia 12 |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 模块定位与边界

老化测试配方描述**被测产品与对应测试配方**，与描述固定机台结构的项目库 `<项目名>.db` 彻底解耦：不同产品在同一台老化柜上测试时，直接切换或装载独立的 `.burnin` 脚本文件，不改动项目拓扑与总线配置。

- **管什么**：配方领域模型（`BurnInRecipe`）、`.burnin` JSON 脚本解析与严格结构校验、配方目录增删改查、从任意外部路径装载 `.burnin` 脚本、默认配方目录设置与桌面管理页。
- **不管什么**：物理拓扑与控制组（见 [topology.md](topology.md)）、硬件通道运行与工步下发（当前尚未挂载到控制组或运行层）。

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
  - 当前仅包含两个确认字段：`Name`（配方名称）与 `ProductName`（产品名称）。
  - 自动去除首尾空白；禁止空串、纯空白、换行或控制字符，单字段最长 `128` 个字符。
  - 允许包含 `/`、`:` 等业务常用符号（如 `12V/2.5A 常温老化`），不与磁盘文件名限制耦合。
  - 零 IO、零序列化依赖，文件路径等存储元数据仅保存在 `Application` 层的 `RecipeDocument(FilePath, Recipe, UpdatedAt)` 中。

---

## 3. `.burnin` 脚本文件格式（Version 1）

配方文件统一采用 `.burnin` 后缀，内部为 UTF-8 JSON：

```json
{
  "version": 1,
  "name": "12V/2.5A 常温老化",
  "productName": "SP-Power-01"
}
```

### 读写与兼容规则
- **手写友好**：写出时保持缩进且中文与 `/` 原样可读；读取时兼容 UTF-8 BOM（如 Windows 记事本保存）、`//` 与 `/* */` 注释以及尾随逗号。
- **严格校验（Fail-Fast）**：
  - 根节点必须为 JSON 对象，`version`、`name`、`productName` 均为必填且不允许重复字段。
  - 出现任何未知字段立即报错拦截，避免手写脚本拼错字段名被静默忽略。
  - `version` 当前为 `1`；遇到高于 `1` 的版本明确提示升级软件；非 UTF-8 编码（如 UTF-16）或单文件超过 `4 MB` 直接拒绝；JSON 语法错误报出具体行号。
- **文件名与配方名解耦**：新建配方时指定 `.burnin` 文件名（拦截路径分隔符与系统保留名，且禁止覆盖已有同名文件）；编辑内部 `name` 或 `productName` 时原子覆盖原文件，不自动重命名磁盘文件。
- **并发与原子落盘**：读取使用共享只读句柄（外部编辑器打开查看时仍可装载）；写入采用同目录 `.tmp` 临时文件刷盘后原子替换。

---

## 4. 桌面端交互与黑匣子记录

- **默认配方目录**：默认位于 `文档\Spiritual Pivot\Recipes`，可在“设置”窗口中查看、更换或恢复默认；尚未创建时首次新建配方自动建目录。
- **侧边栏“测试配方”页**：无需先打开项目即可使用。
  - 支持新建、双击或按钮编辑、确认后删除、刷新目录以及按配方名/产品名/文件名即时搜索。
  - 点击“装载脚本…”可校验并装载配方目录以外的任意 `.burnin` 文件，在列表中直接查看完整路径并原地编辑保存。
  - 目录中若有手写损坏的 `.burnin` 文件，在列表顶部单独列出文件名与错误原因，不拖垮其他正常配方。
- **日志与黑匣子**：新建、修改、删除、装载与装载失败分别记录 `Recipe.Created`、`Recipe.Updated`、`Recipe.Deleted`、`Recipe.Loaded` 与 `Recipe.LoadFailed` 事件。

---

## 5. 当前范围

- 当前配方仅保存配方名称与产品名称，暂未挂载至控制组、控制台或通道运行层，也未定义多阶段老化步骤字段；后续扩充工艺参数时按 `.burnin` 的 `version` 字段平滑演进。

---

## 6. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~BurnInRecipeTests|FullyQualifiedName~KernelBoundaryTests"
```
