# 功能库设计

| 项 | 内容 |
|---|---|
| 状态 | 项目和依赖边界已建好，还没有任何功能 |
| 日期 | 2026-12-24 |
| 涉及工程 | `Functions` |

---

## 1. 放什么

`SpiritualPivot.Functions` 存放程序自动执行的动作。界面和配方需要时从这里取用，不各写一遍。

| 是什么 | 放在哪里 |
|---|---|
| 设备怎么通信 | 独立驱动库 |
| 用哪个点位，写什么值 | 项目配置：[点位表](connectivity.md) 和 [点位绑定](topology.md) |
| 按什么顺序做，怎么算成功 | 功能库 |
| 怎么显示和操作 | `Desktop` |

- 要程序自动执行，并且有顺序、定时或判断的动作，才放进来。只是手动写一个值的，用点位表的“下发”。
- 急停、脱扣、超温断电等安全保护由 PLC 程序完成，不放进来。

## 2. 规则

- 只依赖 `Application` 和 `Kernel`，不引用驱动、通信、存储和界面，由 `FunctionBoundaryTests` 检查。
- 读写点位统一用 `IPointAccess`，代码里不出现点位地址、从站号和 PLC 型号。
- 一个动作一个类，不按模块或点位建。功能之间不互相调用，先后顺序由调用方安排。
- 通道状态用内核已有的 `ChannelState`，不另存一份。

## 3. 验证

```powershell
dotnet test tests/SpiritualPivot.Kernel.Tests/SpiritualPivot.Kernel.Tests.csproj --filter "FullyQualifiedName~FunctionBoundaryTests"
```
