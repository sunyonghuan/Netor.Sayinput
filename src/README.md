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
| `Netor.Sayinput.Cli/` | 无界面宿主 | 控制台冒烟宿主，用于 M2/M3 里程碑的无界面验证 | → Application、Domain |
| [`providers/`](./providers/README.md) | 语音供应商 | Echo、Mosslive、QianwenAsr 子进程 | → Domain |
| [`tools/`](./tools/README.md) | 软件集成扩展 | 每个工具项目对接相应软件，可声明多项工具 | 遵守软件工具契约 |
| [Netor.Model3D.DreamStudio/](./Netor.Model3D.DreamStudio/README.md) | 独立创作工具 T-DS01 | 三维角色、换装和动画工作台（目录已建） | 与生产工程互不引用 |
| `tests/` | — | 单元 / 组件 / 架构 / 集成测试工程，与被测层同名加 `Tests` 后缀 | 引用被测层 |

依赖方向固定为 `Desktop → Application → Domain`；`Infrastructure` 只实现 `Domain` 定义的接口，且**仅允许在 `CompositionRoot` 注册**。禁止循环引用，禁止 `Domain` 反向引用上层。

## 使用方式

构建（在 `src/` 执行）：`dotnet build Netor.Sayinput.slnx`；测试：`dotnet test Netor.Sayinput.slnx`。上述命令已在 T1.1 骨架落地时实测通过（0 警告 0 错误，3 个冒烟测试全绿）。

前置环境：.NET 10 SDK，版本由仓库根 `global.json` 锁定。构建与开发可在任一目标平台进行；发布目标为 Windows x64、macOS x64/Arm64、Linux x64/Arm64，须逐 RID 在对应原生平台验证（Native AOT 交叉编译不可替代原生验证）。

## 维护规则

- 工程目录名、程序集名、命名空间、`README` 标题保持完全一致，统一 `Netor.` 前缀。
- 新增项目须先在 `docs/项目总纲/策划/02-系统架构设计.md` 登记模块编号（M01–M16）与依赖关系，再建目录。
- 除 `CompositionRoot` 外出现对 `Infrastructure` 的引用即视为设计错误。
- Native AOT 兼容要求见 `docs/项目总纲/策划/04-模块详细设计.md` §4.4：不引入动态反射、动态代码生成与不受支持的序列化路径。
- 本目录人工维护，随源码一并提交 Git。
