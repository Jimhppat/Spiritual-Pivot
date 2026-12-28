# 离线登录与角色分级设计

| 项 | 内容 |
|---|---|
| 状态 | 四级角色模型、内置无密码开发者账号 `Jimhppat`、本机 SQLite 多账号库、PBKDF2 密码哈希、启动登录窗口、记住上次账号与密码、设置页账号管理与切换账号均已实现；参数类点位已按角色限制下发，其他页面权限待后续接入 |
| 日期 | 2026-12-24 |
| 技术栈 | .NET 10 / C# 14 / SQLite + Dapper / `PBKDF2-SHA256` / Avalonia 12 |
| 涉及工程 | `Kernel`、`Application`、`Persistence`、`Desktop` |

---

## 1. 模块定位与边界

上位机长期运行在离网或内网环境，本模块提供**零网络依赖的本机多账号离线认证与角色分级基础**：

- **管什么**：四级内置角色定义、账号模型与内置开发者不变量、本机 SQLite 多账号存储、空密码与加盐密码双态校验、本机记住上次账号与免密登录令牌、程序启动前登录拦截、运行期无损切换账号、设置页多账号增删改密及黑匣子审计记录。
- **不管什么**：具体业务页面与操作按钮按角色放行/拦截（目前只有[参数类点位](connectivity.md#参数类点位)限制了下发，其他页面尚未绑定权限）。

```mermaid
flowchart LR
    UI["Desktop (启动登录窗口 / 设置页账号管理与切换)"]
    Session["Application (AuthSession / IUserStore / ILoginCache)"]
    Kernel["Kernel (UserRole / UserAccount: 纯领域模型)"]
    Store["Persistence (SqliteUserStore + PasswordHasher + JsonLoginCache)"]

    UI --> Session
    Session --> Kernel
    Store --> Session
    Store --> Kernel
```

---

## 2. 内核角色与账号模型（`SpiritualPivot.Kernel.Auth`）

### 2.1 四级角色（`UserRole`）
枚举数值直接用于 SQLite 持久化，禁止修改已有数值：

| 枚举值 | 名称 | 显示名 | 定位 |
|---|---|---|---|
| `1` | `Operator` | 操作员 | 产线日常作业 |
| `2` | `Technician` | 技术员 | 换线调参、日志与报警排查 |
| `3` | `Engineer` | 工程师 | 测试配方、逻辑分区与工艺配置 |
| `4` | `Developer` | 开发者 | 厂家研发、机台硬件配置与最高管理 |

### 2.2 账号规则（`UserAccount`）
- 标识采用合法 **UUID v7**；账号名去首尾空白，禁止空串与控制字符，最长 `64` 字符，唯一性按大小写不敏感检查，显示保留原大小写。
- **内置开发者账号**：固定账号名 `Jimhppat`，角色固定为 `Developer(4)`，`IsBuiltIn = true`。禁止删除、禁止改名、禁止降级；密码默认为空以便开发期快速进入，支持后续设置密码或再次清空密码。
- 其他新建账号同样允许留空密码（无密码登录）或设置密码。

---

## 3. 存储、密码哈希与“记住密码”机制

账号数据存放在本机当前用户目录，与具体测试项目解耦（切换项目无需重新配置账号）：

```text
%LOCALAPPDATA%\Spiritual Pivot\
  auth.db       ← SQLite 多账号库（user_version = 1）
  login.json    ← 上次登录账号与免密随机令牌缓存
```

### 3.1 密码存储与校验（`SqliteUserStore` / `PasswordHasher`）
- **首次启动自动建库**：若库中尚无内置账号，自动写入无密码的 `Jimhppat`（开发者）。
- **无密码账号**：`PasswordHash` 与 `PasswordSalt` 同时为 `NULL`。登录时密码框留空直接通过；若误输入非空字符则明确提示“该账号未设置密码，请留空直接登录”。
- **有密码账号**：使用 `Rfc2898DeriveBytes.Pbkdf2`（`SHA-256`、16 字节随机盐、100,000 次迭代）生成 32 字节摘要，使用 `CryptographicOperations.FixedTimeEquals` 恒定时间核对；禁止纯空白或含控制字符的密码。磁盘任意文件中均不保存明文密码。

### 3.2 记住上次账号与免密令牌（`JsonLoginCache`）
- 每次登录成功后，将当前账号名写入 `login.json` 的 `lastUsername`，下次打开登录框自动填入。
- 勾选“记住密码”登录有密码的账号时：
  - 生成 32 字节密码学随机令牌写入 `login.json`，同时仅将该令牌的 `SHA-256` 摘要存入 `auth.db` 的 `RememberTokenHash` 列。
  - 下次打开登录框自动进入“已记住密码”状态，无需输入密码即可直接按回车或点“登录”通过令牌核验。
  - 用户在登录框切换账号、主动修改密码框或取消勾选“记住密码”时，立即退出令牌免输态并改走密码校验；账号修改或清空密码后，数据库中的旧令牌摘要一并清除失效。

---

## 4. 桌面端交互与黑匣子审计

- **启动拦截**：程序启动时先居中弹出 `LoginWindow`（尚未创建 `MainWindow`，不加载驱动、不打开项目、不占用串口）；在登录框点“退出”或关闭窗口则直接退出程序；登录通过后才创建并展示主窗体。
- **运行期切换账号**：主窗体不显示当前账号。在“设置”窗口的“账号”分组选中另一个账号，点“切换账号”，在弹出的登录框中验证。选中当前账号时按钮变灰。切换成功后立即更新当前会话操作人，**不断开后台已连接的总线与运行状态**。
- **设置页账号管理**：在“设置”窗口左侧切换到“账号”分组，可查看全部本地账号及状态（`内置` / `当前登录`），支持新建账号、双击或点“编辑”修改名称/角色/密码（保持原密码、修改密码、清空密码），以及删除非内置且非当前已登录的账号。
- **黑匣子记录**：登录、切换账号、登录失败及账号增删改分别记录 `Auth.Login`、`Auth.Switched`、`Auth.LoginFailed`、`Auth.UserCreated`、`Auth.UserUpdated`、`Auth.UserDeleted` 与 `Auth.StoreFailed`（详见 [blackbox.md](blackbox.md)）。

---

## 5. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~AuthDomainAndStoreTests|FullyQualifiedName~AuthSessionAndViewModelTests|FullyQualifiedName~KernelBoundaryTests"
```
