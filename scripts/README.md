# scripts

可重复执行的构建、验证与维护脚本。脚本里放真实逻辑，根目录只保留薄入口。

## 用途与边界

- 存：构建、发布、验证、初始化、维护类脚本；被根目录 `.cmd` / `.sh` 薄入口调用的实现。
- 不存：源码（→ `src/`）、文档（→ `docs/`）、产物（→ `releases/`、`.tmp/`）、一次性试验脚本（→ `.tmp/`，不入库）。
- 与 `build/` 的分工：`build/` 存放 `build.ps1` / `build.sh` 等**构建专用**脚本；`scripts/` 存其余可重复脚本。

## 文件说明

| `new-pinyin-table.py` | 生成并校验 `res/kws/pinyin-table.bin`（汉字读音表） | 已创建，已实测 |
| `new-app-icons.py` | 生成应用图标候选并落地选定的 `res/icons/app.ico` 与 `app.png` | 已创建，已实测 |
| `release.ps1` | 发布实现：递增版本号、逐平台 AOT 发布、打包（含 zip Unix 权限位）、模型包内容寻址上传、推送 | 已创建，已实测（`0.1.0`–`0.1.2`） |
| `run.ps1` | 启动调试，拉起本地运行环境 | 待创建，视项目启动入口而定 |
| 其他 | 验证、初始化、模型校验等 | 按需新增 |

当前有 `new-pinyin-table.py`、`new-app-icons.py` 与 `release.ps1` 三个脚本。

## `new-app-icons.py`

以 Pillow 在 4 倍超采样画布上绘制应用图标候选，输出 PNG（1024 / 256）与多尺寸 ICO（16–256）。

| 项 | 内容 |
| --- | --- |
| 前置条件 | Python 3.10+；`pip install pillow`（实测 12.2.0） |
| 参数 | `--out <目录>`（默认 `resources/icons/candidates`，已忽略）；`--check` 只渲染不写文件；`--promote <候选名>` 额外把该候选写入 `res/icons/app.ico` 与 `res/icons/app.png` |
| 执行目录 | 仓库根 |
| 退出码 | 0 成功；1 渲染异常或 `--promote` 指定了不存在的候选 |
| 副作用 | 写 `resources/icons/candidates/`；带 `--promote` 时覆盖 `res/icons/app.ico`、`res/icons/app.png` |
| 幂等 | 是；同样输入产出同样字节 |

候选清单见脚本输出与 `preview-board.png`（含 32/16 px 小尺寸实际渲染）。选中后由 csproj 自动接入：`app.ico` 作为 Windows PE 图标，`app.png` 作为 Avalonia 窗口图标；两文件缺失时构建照常，只是没有图标。

## `new-pinyin-table.py`

为 C# 侧「唤醒词 → KWS 音素串」提供离线读音数据。运行时不依赖 Python，只读取本脚本产出的二进制表。

**为何是 Python 而不是 PowerShell**：读音必须由 `pypinyin` 导出才能与已完成听觉验证的样本逐字节一致（见 `docs/语音唤醒/策划/01-唤醒词关键词生成规范.md` §10.1），而 PowerShell 无法调用该库。**此脚本仅开发机执行，不进发布产物**。

| 项 | 内容 |
| --- | --- |
| 前置条件 | Python 3.10+；`pip install pypinyin`（生成时实测 0.55.0） |
| 参数 | 无；`--check` 只校验不写文件 |
| 执行目录 | 仓库根（内部以脚本自身位置推导仓库根，不硬编码绝对路径） |
| 退出码 | 0 成功；1 生成或校验失败（含缺 pypinyin、样本不一致、表内容与 pypinyin 漂移） |
| 副作用 | 覆盖写 `res/kws/pinyin-table.bin`；不联网，不改动其他文件 |
| 幂等 | 是；同一 pypinyin 版本重复执行产出逐字节相同 |

自检 4 项：全量逐字比对、`charMap` 越界检查、固定样本逐字节比对（`小月` → `x iǎo y uè`）、模型存在时校验 1379 个音节全部被 `tokens.txt` 覆盖。

## 使用方式

无可用命令。规范要求所有脚本文档化以下内容，新建脚本时必须一并写入本节：

- 前置条件（SDK 版本、模型是否就位）
- 参数与默认值
- 执行目录（统一在仓库根执行）
- 退出码含义
- 副作用（写哪个目录、是否覆盖文件、是否需要联网）

## 维护规则

- 命名：PowerShell 用 `Verb-Noun.ps1`，Shell 用 kebab-case，Python 用 kebab-case（与 Shell 一致，本仓暂未单列 Python 约定）。
- 脚本必须幂等、可重跑；失败用非 0 退出码明确报错，不吞异常。
- 路径统一以脚本自身位置推导仓库根，不硬编码 `E:\...` 绝对路径。
- 禁止在脚本中写入真实 Token、密钥或用户数据；需要凭据时从环境变量或本地未入库配置读取。
- 人工维护，随源码提交 Git。
