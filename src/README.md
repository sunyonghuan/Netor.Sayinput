# src

本目录存放 Sayinput 的**生产源码与测试代码**，按《项目结构与命名规范》§二 与 `docs/项目总纲/策划/02-系统架构设计.md` 的分层落地。

## 用途与边界

- 存：C# 工程（`.csproj`）、源码、测试工程与解决方案文件。
- 不存：文档（→ `docs/`）、体积大的模型与运行时资源（→ `models/`、`resources/`）、构建产物（`bin/`、`obj/` 已忽略）、可重复脚本（→ `scripts/`、`build/`）。

## 结构与入口

| 目录 | 层 | 职责 | 依赖 |
| --- | --- | --- | --- |
| `Netor.Sayinput.Domain/` | 最内层 | 领域模型、接口定义、纯逻辑（状态转移规则、命令词匹配等）、领域事件 | 不引用其他层 |
| `Netor.Sayinput.Application/` | 中间层 | 状态机执行器、主循环、会话编排、模型预热与代次号管理 | → Domain |
| `Netor.Sayinput.Infrastructure/` | 外层实现 | 音频采集、进程内推理、Win32 集成、TTS 播报、平台服务，实现 Domain 接口 | → Domain |
| `Netor.Sayinput.Desktop/` | 宿主 | Avalonia + TKCode.Arc 界面、托盘、单实例、依赖注入组合根 | → Application、Domain |
| `tests/` | — | 单元测试与集成测试工程，与被测层同名加 `Tests` 后缀 | 引用被测层 |

依赖方向固定为 `Desktop → Application → Domain`；`Infrastructure` 只实现 `Domain` 定义的接口，且**仅允许在 `CompositionRoot` 注册**。禁止循环引用，禁止 `Domain` 反向引用上层。

## 使用方式

工程文件尚未创建，因此暂无经过验证的构建与测试命令。工程落地并按 `docs/项目总纲/策划/08-测试计划.md` 实测通过后，再把 `dotnet build` / `dotnet test` 的完整命令（含执行目录）写入本文件与根 `README.md`。

前置环境：Windows 10 1809+ / Windows 11 x64，.NET 10 SDK。

## 维护规则

- 工程目录名、程序集名、命名空间、`README` 标题保持完全一致，统一 `Netor.` 前缀。
- 新增项目须先在 `docs/项目总纲/策划/02-系统架构设计.md` 登记模块编号（M01–M16）与依赖关系，再建目录。
- 除 `CompositionRoot` 外出现对 `Infrastructure` 的引用即视为设计错误。
- Native AOT 兼容要求见 `docs/项目总纲/策划/04-模块详细设计.md` §4.4：不引入动态反射、动态代码生成与不受支持的序列化路径。
- 本目录人工维护，随源码一并提交 Git。
