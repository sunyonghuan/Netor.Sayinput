# Netor.Sayinput

**把「说话」变成「已整理的文字」，并直接落进当前已激活的输入框。**

完整链路：`按住热键说话 → 音频采集与 VAD 切句 → Qwen3-ASR 转写 → 本地 LoRA 整理成书面语 → 定位前台焦点输入框 → 粘贴回填（可选自动回车）`。

Sayinput 是语音输入工具 Saymore 的 C# 原生重写版：输入法级桌面工具，常驻后台、无主窗口打扰；ASR 与文本整理全部本地推理，不依赖云端 LLM。

**跨平台**：首版覆盖三个桌面系统、五个发布目标 —— Windows x64、macOS x64 / Arm64、Linux x64 / Arm64（Linux 同时覆盖 X11 与 Wayland）。技术栈 .NET 10 + Avalonia + TKCode.Arc UI + 进程内推理（Qwen3-ASR GGUF）；全局热键、焦点定位、剪贴板注入、单实例、开机自启、TTS 等系统集成统一通过平台适配层实现，平台权限或桌面协议不允许自动注入时，降级为复制到剪贴板并提示手动粘贴。

## 主要能力

| 能力 | 说明 |
| --- | --- |
| 按住说话（PTT） | 按住组合键（默认 `左Win + 左Alt`）说话，松开即整理并回填；含预录与尾音保护 |
| 语音唤醒 | 说唤醒词（默认「小月」）进入聆听态，静默超时自动休眠；唤醒词可在配置中修改 |
| 语音切句 | Silero VAD 按静音自动切句，长段听写边说话边出字 |
| 转写与过滤 | Qwen3-ASR 转写，置信度过滤、中英限定、日韩误识别丢弃 |
| 文本整理 | 合一 LoRA 四人格：小范围、深度、邮件、00后 |
| 面板缓冲 | 玻璃面板累积未发送文字，可手改、可逐句回退 |
| 命令词 | 「发送」「回退」「清空」「整理」「休眠」「退出」等语音命令 |
| 回填注入 | 定位前台可编辑控件，粘贴或复制，可选自动回车 |
| 语音反馈 | 唤醒应答、错误提示、催办播报；优先使用可用合成后端，Windows SAPI 仅作 Windows 平台后备 |
| 提醒与催办 | 定时提醒、对话式创建、循环催办直到应答「知道了」 |
| 热词偏置 | 静态术语、屏幕上下文提词、历史发送热词学习 |

## 目录结构

| 路径 | 用途 | Git 策略 |
| --- | --- | --- |
| `src/` | 生产源码与测试：Domain / Application / Infrastructure / Desktop / Cli + `tests/` | 跟踪 |
| `docs/` | 项目总纲与 16 个功能文件夹（各含 `策划/执行/记录/备档`） | 跟踪 |
| `scripts/` | 可重复的构建、发布、验证脚本（当前仅 README，脚本随发布流程补充） | 跟踪 |
| `build/` | 构建脚本目录（脚本入库，`bin/`、`obj/` 忽略） | 跟踪脚本 |
| `tools/` | 项目内辅助工具与小程序（当前仅 README） | 跟踪 |
| `res/` | 需入库的小体积静态资源（图标、提示音源文件） | 跟踪 |
| `deploy/` | 部署模板与自启/卸载说明，仅脱敏模板 | 跟踪模板 |
| `releases/` | 发布产物，可重建 | 整个目录忽略 |
| `models/` | 模型资产（ASR GGUF、mmproj、整理 LoRA、VAD、KWS），约 1.6 GB | 整个目录忽略 |
| `resources/` | 体积大、可重建的运行时素材 | 整个目录忽略 |
| `.tfs/` | 本机 TFS 工作区配置与凭据 | 整个目录忽略 |
| `.tmp/` | 日志、实验、测试输出等可清理产物 | 整个目录忽略 |
| `.gitignore`、`.gitattributes` | Git 忽略与换行规则 | 跟踪 |

目录职责与命名依据《项目结构与命名规范》§二、§4.1；每个基础目录都有 `README.md` 说明存什么、不存什么与维护规则。
文档结构：

```text
docs/
├─ README.md                 文档中心：目录结构、功能索引、阅读顺序、硬约束
├─ 项目总纲/                 跨模块结论的唯一归属地
│  ├─ 策划/                  00~09 十份总纲文档
│  ├─ 执行/  记录/  备档/
├─ 按住说话/  语音唤醒/  音频处理/  语音识别/
├─ 文本整理/  文本缓冲与面板/  命令词/  回填注入/
├─ 语音反馈/  提醒与催办/  热词偏置/  悬浮界面/
├─ 系统集成/  推理引擎/  设置与配置/  会话编排/
│  └─ 以上 16 个功能文件夹各自包含 策划/ 执行/ 记录/ 备档 与 README.md
├─ 开发接口/                 对外公开接口（豁免四件套，当前无对外接口）
└─ 文档模板/                 功能文件夹与四件套 README 模板
```

功能文件夹与 `01-需求规格说明.md` 的 FR 分类、`02-系统架构设计.md` §3 的 M01–M16 模块一一对应。

## 快速开始

1. 前置环境：.NET 10 SDK，版本由仓库根 `global.json` 锁定（当前 `10.0.404`，`latestPatch` 前滚）。发布目标为 Windows x64、macOS x64/Arm64、Linux x64/Arm64，Linux 需同时适配 X11 与 Wayland；发布能力须逐 RID 在原生平台验证。
2. 模型资产：按 `docs/项目总纲/策划/06-推理引擎方案.md` §7 的清单放入 `models/`，含 ASR 主模型、mmproj、整理 LoRA 与提示词、Silero VAD、KWS 唤醒模型。
3. 构建（在 `src/` 执行）：`dotnet build Netor.Sayinput.slnx`，已在 T1.1 骨架落地时实测通过（0 警告 0 错误）。
4. 测试（在 `src/` 执行）：`dotnet test Netor.Sayinput.slnx`。
5. 启动：暂无图形界面入口（`Netor.Sayinput.Desktop` 仍为类库，Avalonia 接入后改为可执行宿主）。当前只提供 `Netor.Sayinput.Cli` 的无界面冒烟命令，见下表。
6. 发布：尚未建立发布脚本。首批发布须为 Self-Contained + Native AOT，并逐 RID 在对应原生系统上验证；发布脚本在具备发布流程后按规范补充 `scripts/release.ps1` 与根目录薄入口。

## 常用命令

| 操作 | 命令 | 说明 |
| --- | --- | --- |
| 确认仓库根 | `git rev-parse --show-toplevel` | 在仓库根目录执行，应输出本仓库路径 |
| 校验忽略规则 | `git check-ignore -v --no-index -- models/x.gguf resources/x.png` | 在仓库根目录执行，确认模型与资源不入库 |
| 构建解决方案 | `dotnet build Netor.Sayinput.slnx -c Debug` | 在 `src/` 执行，T1.8 时实测 0 警告 0 错误 |
| 运行全部测试 | `dotnet test Netor.Sayinput.slnx -c Debug` | 在 `src/` 执行，覆盖 Domain / Infrastructure / Architecture 等测试工程 |
| 单实例冒烟 | `dotnet Netor.Sayinput.Cli/bin/Debug/net10.0/Netor.Sayinput.Cli.dll --single-instance <安装目录> <停留秒>` | 在 `src/` 执行，验证互斥锁与重复实例退出 |
| 崩溃标记冒烟 | `dotnet Netor.Sayinput.Cli/bin/Debug/net10.0/Netor.Sayinput.Cli.dll --crash-test <日志目录>` / `--crash-check <日志目录>` | 在 `src/` 执行，验证转储生成与待处理标记检测 |
| 配置迁移冒烟 | `dotnet Netor.Sayinput.Cli/bin/Debug/net10.0/Netor.Sayinput.Cli.dll --config-smoke <验证目录>` | 在 `src/` 执行，验证迁移与未知字段保留 |

## 文档导航

- [文档中心与索引](./docs/README.md)
- [项目总纲](./docs/项目总纲/README.md)：需求、架构、流程、设计、测试、计划
- [文档模板](./docs/文档模板/README.md)：新建功能文件夹与四件套 README 的模板
- [AI 协作规范](./AGENTS.md)

## 规范来源

本项目遵循 [Netor 开发文档规范仓库](https://tfs.netor.me/%E4%B8%89%E6%A0%BC%E7%9B%98%E5%AD%90/%E5%BC%80%E5%8F%91%E6%96%87%E6%A1%A3/_git/%E5%BC%80%E5%8F%91%E6%96%87%E6%A1%A3) 中的项目结构、Git 及适用的开发规范。

- 规范版本：`每日更新` 分支提交 `85fa2eef90d839260ddc689d09552f8ace7f4652`
- 项目内规范路径：无（未复制规范仓库，按 `AGENTS.md` 记录的地址读取）

## 维护约定

- 项目、程序集与命名空间统一使用 `Netor.` 前缀，源代码工程目录命名与之一致。
- 源码、测试、文档、可分发资源与临时产物边界清晰，遵循《项目结构与命名规范》。
- 模型与静态资源体积大，不入库，按文档说明从制品库或发行包获取。
- 未验证的命令不写入本文件；变更目录结构时同步更新本文件、`docs/README.md` 与 `AGENTS.md`。
