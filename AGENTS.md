# Spiritual Pivot 开发约束（AGENTS.md）

动代码或文档前先看本文件，按文档标注的当前阶段推进，不越界铺摊子。

## 1. 必读文档

- 整体架构与进度：[docs/architecture/overview.md](docs/architecture/overview.md)
- 模块设计：`docs/modules/`（如 [拓扑与通道](docs/modules/topology.md)、[连接与模块](docs/modules/connectivity.md)、[硬件接入与仿真](docs/modules/device-access.md)）
- 桌面界面规范：[docs/ui/visual-style.md](docs/ui/visual-style.md)

## 2. 架构与界面红线

- 依赖方向按 `docs/architecture/overview.md` 来：`Kernel` 不依赖外部（无 `System.IO`、`System.Net`、`System.Threading` 及原生 DLL 调用，由 `KernelBoundaryTests` 守护）；`Persistence`、`Communication`、`Drivers` 互不依赖，由 `Desktop` 统一组装。
- 换硬件、换存储或换界面要改的代码，不放进 `Kernel`。
- `Kernel` 不存串口、IP、从站号、设备型号和协议报文；`Desktop` 以外的项目不引用 Serilog，统一用 `Trace.TraceWarning` / `Trace.TraceError` 输出诊断。
- 开发和检查桌面界面必须遵循 [UI 视觉规范](docs/ui/visual-style.md)：全项目界面不出现常驻说明小字、二级标题或重复的装饰性标题；字段名与值就近排布，保留必要的状态、错误和操作确认。

## 3. 坚决不过度设计

- 只做当前已确认的需求，不提前写工厂、消息总线、状态机框架或空扩展点。
- 能 1 个接口 + 1 个类说清就不乱拆；.NET 自带的 `TimeProvider`、`IAsyncDisposable`、`Lock` 直接用。
- 拒绝空壳抽象：如果抽完反而让适配器到处手写并发锁和状态同步，说明切错了，必须重切。
- 文档标注“当前不做”的能力，不在代码里预埋占位接口或开关。

## 4. 坚决不欠技术债

- 核心流程不留 `TODO`，不空 `catch` 吞异常，不用 `Thread.Sleep` 糊弄时序。
- 异步、取消、超时、重连、跨进程锁和关句柄的并发竞态一次写透，退出时释放干净。
- 报错分清“连接/总线故障”与“单从站失败或被拒绝”，单台设备异常绝不拖垮整条总线上的其他设备。
- 核心逻辑不靠真机就能跑单元测试；关键状态变化和报错必须打日志。
- 顺手看到命名混乱或重复样板代码，当场理顺，不留到“以后重构”。

## 5. 类长度与拆分（拒绝上帝类）

- 一个类只管一件事，坚决不写什么都往里塞的上帝类。
- 单类尽量控制在 **300 行以内**；超过 **400 行** 或明显干了两件以上的事，必须按职责拆开（含 `partial` 拆分后的逻辑类总长）。
- 单个方法尽量不超过 **50 行**、嵌套不超过 **3 层**，但不为了凑行数把简单逻辑拆得稀碎。

## 6. 注释规范

- 注释只用一句短话讲清用途，禁止长篇大论把边界和流程全塞进 `/// <summary>`。
- 名字一眼能看懂的，不写废话注释；详细规则放 `docs/` 和单元测试。
- 注释最多不能超过 30 个字。

## 7. 文档与改动规矩

- 文档用大白话写，做到哪写到哪，没定的不写；同一件事只写一处，别处放链接。
- 改了架构、公开接口、存储结构或状态行为，同一次改动里把 `docs/` 同步更新。
- 需求不清、架构取舍或高风险操作，先给方案请示确认，不擅自拍板。
