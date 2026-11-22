# src/tests

测试工程目录。测试工程与被测工程同名并加 `Tests` 后缀，位置在 `src/tests/` 下（《项目结构与命名规范》§二 结构）。

## 用途与边界

- 存：单元测试、集成测试工程与测试辅助代码（伪实现、固定样本、基准）。
- 不存：生产逻辑、真实模型文件、录制的用户音频与任何用户数据。样本音频须为合成或脱敏素材，放 `resources/` 或测试工程内的 `Assets/` 并由 `.gitignore` 控制。

## 结构与分层

| 工程 | 范围 | 是否依赖模型 |
| --- | --- | --- |
| `Netor.Sayinput.Domain.Tests/` | 状态机转移、命令词匹配、置信度过滤、文本规则 | 否 |
| `Netor.Sayinput.Application.Tests/` | 会话编排、预热代次号、提醒与催办流程 | 否，外部依赖用伪实现 |
| `Netor.Sayinput.Infrastructure.Tests/` | 组件测试：真实 IO 桩推理（音频切句、配置、日志等） | 否 |
| `Netor.Sayinput.Architecture.Tests/` | 分层规则校验（AT-01..15） | 否 |
| `Netor.Sayinput.Integration.Tests/` | 真实模型推理、音频采集、UIA 注入、TTS | 是 |

## 执行约定

- 单元测试与集成测试**分开执行**：涉及模型的测试一律归入集成测试，不混入单元测试套件。
- 测试文件名与被测类型同名加 `Tests` 后缀，例如 `CommandMatcherTests.cs` 对应 `CommandMatcher`。
- 性能结论必须写明测量条件（硬件、模型是否常驻、样本量），并对照 `docs/项目总纲/策划/01-需求规格说明.md` 的 NFR 目标值。
- 构建命令（在 `src/` 执行）：`dotnet build Netor.Sayinput.slnx`；测试命令：`dotnet test Netor.Sayinput.slnx`。

## 维护规则

- 硬约束：状态机每次新增或修改转移，必须同时补单元测试（`AGENTS.md` §2.4 第 6 条）。
- 测试不得访问网络、注册表或用户目录的真实数据；需要时用临时目录并在用例结束清理。
- 测试输出写入 `.tmp/`，该目录不入库、可随时清理。
- 人工维护，随源码提交 Git。
