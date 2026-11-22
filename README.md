# Netor.Sayinput

Sayinput 是语音输入工具 Saymore 的 C# 原生重写版：按住一个键、说一段话、松开就在光标处得到整理好的文字。

目标平台 Windows 10 1809+ / Windows 11 x64；技术栈 .NET 10 + Avalonia + TKCode.Arc UI + 进程内推理（Qwen3-ASR GGUF）。

## 目录结构

| 路径 | 用途 | Git 策略 |
| --- | --- | --- |
| `docs/` | 项目策划与设计文档（现状基线 00~09） | 跟踪 |
| `models/` | 模型资产（ASR GGUF、VAD、KWS、整理 LoRA），约 1.6 GB | 整个目录忽略 |
| `resources/` | 图标、提示音等静态资源 | 整个目录忽略 |
| `.tfs/` | 本机 TFS 工作区配置与凭据 | 整个目录忽略 |
| `.tmp/` | 日志、实验、测试输出等可清理产物 | 整个目录忽略 |
| `.gitignore` | Git 忽略规则 | 跟踪 |

`src/`、`tests/`、`scripts/`、`build/`、`releases/`、`tools/`、`res/`、`deploy/` 尚未创建：当前仓库只有策划文档与模型资产，待源码工程落地时按《项目结构与命名规范》建立并补充各自 `README.md`，不为凑结构创建空目录。

## 快速开始

1. 前置环境：Windows 10 1809+ / Windows 11 x64，.NET 10 SDK（含 Avalonia 模板）。
2. 启动：暂无启动入口。源码工程尚未创建，不提供未经验证的启动命令。
3. 构建与测试：暂无。解决方案与测试工程尚未创建，不提供未经验证的命令。
4. 发布：不适用。发布脚本在具备发布流程时按规范补充 `scripts/release.ps1` 与根目录薄入口。

## 常用命令

| 操作 | 命令 | 说明 |
| --- | --- | --- |
| 确认仓库根 | `git rev-parse --show-toplevel` | 在仓库根目录执行，应输出本仓库路径 |
| 校验忽略规则 | `git check-ignore -v --no-index -- models/x.gguf resources/x.png` | 在仓库根目录执行，确认模型与资源不入库 |

## 文档导航

- [文档说明与索引](./docs/README.md)
- [AI 协作规范](./AGENTS.md)

## 规范来源

本项目遵循 [Netor 开发文档规范仓库](https://tfs.netor.me/%E4%B8%89%E6%A0%BC%E7%9B%98%E5%AD%90/%E5%BC%80%E5%8F%91%E6%96%87%E6%A1%A3/_git/%E5%BC%80%E5%8F%91%E6%96%87%E6%A1%A3) 中的项目结构、Git 及适用的开发规范。

- 规范版本：`每日更新` 分支提交 `85fa2eef90d839260ddc689d09552f8ace7f4652`
- 项目内规范路径：无（未复制规范仓库，按 `AGENTS.md` 记录的地址读取）

## 维护约定

- 项目、程序集与命名空间统一使用 `Netor.Sayinput` 前缀，源代码工程目录命名与之一致。
- 源码、测试、文档、可分发资源与临时产物边界清晰，遵循《项目结构与命名规范》。
- 模型与静态资源体积大，不入库，按文档说明从制品库或发行包获取。
- 未验证的命令不写入本文件；变更目录结构时同步更新本文件与 `docs/README.md`。
