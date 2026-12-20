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
| `dev-providers.ps1` | 为宿主 RID 发布 `speechs/<id>/<rid>/<段名>(.exe)`（段名 = provider id 各段 PascalCase 拼接），供 `dotnet run` 调试期看到供应商下拉与命令按钮 | 已创建，已实测（`win-x64`：echo + mosslive） |
| `debug.ps1` | 一键构建并启动调试实例：环境/单实例/供应商产物自检 → 构建 → 启动 → 打印日志尾部与 ERROR 摘要 | 已创建，已实测（`win-x64`，Debug，后台启动成功） |
| 其他 | 验证、初始化、模型校验等 | 按需新增 |

当前有 `new-pinyin-table.py`、`new-app-icons.py`、`release.ps1`、`dev-providers.ps1` 与 `debug.ps1` 五个脚本。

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

## `dev-providers.ps1`

为**宿主 RID** 发布 `speechs/` 下所有供应商子进程，产物落到 `speechs/<id>/<rid>/<段名>(.exe)`（段名 = provider id 各段 PascalCase 拼接，与 `release.ps1` 同一位置，已被 `.gitignore` 忽略）。

**为何需要它**：开发期 `dotnet run` 的安装目录是 `AppContext.BaseDirectory`，即 `src/Netor.Sayinput.Desktop/bin/<Config>/net10.0/`。那里原本只有 `terms.txt` 与 `models` / `kws-model` 两个 junction，没有 `speechs/`，`ProviderRegistry` 扫出「可用 0，不可用 0」，设置页的供应商下拉是空的。`Netor.Sayinput.Desktop.csproj` 的 `LinkLocalSpeechs` target 已把仓库 `speechs/` 挂到输出目录；本脚本补齐另一半——当前 RID 的 `provider` 产物本身不在仓库里。

| 项 | 内容 |
| --- | --- |
| 前置条件 | .NET 10 SDK；`speechs/<id>/manifest.json` 存在 |
| 参数 | `-ProviderId <id>`（可重复，缺省全部）；`-Force`（重发已存在的产物） |
| 执行目录 | 仓库根 |
| 退出码 | 0 成功；1 无法映射 RID、工程缺失、`dotnet publish` 失败、产物含托管运行时或入口未生成 |
| 副作用 | 写 `speechs/<id>/<rid>/`；临时目录 `.tmp/dev-providers/` 用完即删；不联网、不入库 |
| 幂等 | 是；已存在默认跳过，`-Force` 重新发布同样内容 |

只发布宿主 RID：交叉 RID 的产物无法在本机执行，也不参与本机验证。发布后重启 `dotnet run` 即可在设置页看到供应商与字段下拉。

## `debug.ps1`

开发期一键启动：构建并拉起 Debug 实例，顺带把「看起来没启动」「供应商下拉是空的」「只出托盘没主界面」这三类误判挡在前面。根目录 `debug.cmd` 是薄入口。

执行顺序：环境自检（SDK、Desktop 工程、`models/` 关键资产）→ 单实例自检（已有进程默认拦下）→ 供应商产物自检（缺 `speechs/<id>/<rid>/<段名>(.exe)` 时自动调 `dev-providers.ps1` 补齐）→ `dotnet build` → 启动 `bin/<Config>/net10.0/Sayinput(.exe)` → 打印最后 400 行里的 ERROR 摘要与日志尾部。

启动前会把 `%LOCALAPPDATA%\Sayinput\.launch-count` 临时置为 `1`，让本次启动直接打开主界面（启动次数 ≥ 2 时只出托盘与胶囊）；脚本结束（含 Ctrl+C）把原值写回。

| 项 | 内容 |
| --- | --- |
| 前置条件 | .NET 10 SDK；PowerShell 7（`pwsh`）；`models/` 关键资产（缺失只告警，进程内推理不可用） |
| 参数 | `-Configuration Debug\|Release`（默认 Debug）；`-Detached` 后台启动；`-Kill` 先结束已有实例；`-SkipProviders` 跳过供应商自检；`-ForceProviders` 强制重发子进程；`-NoBuild` 跳过构建；`-KeepLaunchCounter` 不改启动计数；`-LogTail <n>` 日志尾部行数（默认 40，0 关闭） |
| 执行目录 | 仓库根（也可直接双击 `debug.cmd`） |
| 退出码 | 0 成功；1 环境缺失、已有实例、供应商补齐失败、构建失败或进程启动即退出 |
| 副作用 | 写 `bin/<Config>/`；可能触发 `dev-providers.ps1` 的 AOT 发布；临时改写并还原 `.launch-count`；不联网 |
| 幂等 | 是；可反复执行，已发布的供应商产物默认跳过 |

已知输出：

- **采集打不开（没有录音端点）**：日志出现 `WASAPI 无法打开采集设备：系统没有默认录音设备`（WARN），重试间隔按 1/1/2/4/8/16/30 秒退避，不再每秒刷屏。
  脚本会区分「注册表 ACTIVE 条目数」与「应用实际枚举到的端点数」：两者不一致时提示当前可能是远程桌面会话且未开麦克风重定向（mstsc → 本地资源 → 远程音频 → 录音）。
- **采集线程异常退出**：旧版本会打印每秒一条的 `0x80070490` ERROR；当前版本只在 `WASAPI 采集线程异常退出` 时给出该项提示。

## 无麦克风的链路验证（`Netor.Sayinput.Cli --replay-wav`）

不是脚本，是 CLI 子命令。没有录音端点时用它验证「采集之后」的整条链路：门控 → 入队 → VAD 切句 → 转写 → 过滤 → 整理。回放源按真实时间节奏推块，切句器与门控都是生产实例，唯一被替换的是采样来源。

前置条件：.NET 10 SDK；`models/` 下的 ASR GGUF、mmproj、`silero_vad.onnx`（整理另需 `polish_lora`）；一个 16 位 PCM WAV。

参数：WAV 路径（必填，只接受一个）；`--polish <Light\|Deep\|Mail\|GenZ\|Tech\|Spec\|Review>`（默认不整理）；`--install <目录>`（默认可执行文件目录）；`--user-data <目录>`（默认 `%LOCALAPPDATA%\Sayinput`）；`--timeout <秒>`（默认 900）；`--verbose`。

执行目录：`src/`。强制进程内推理，HTTP 与供应商会被换回 `InProcess`，避免把外部进程的不确定性叠进调试路径。

```powershell
cd E:\Netor.me\Netor.Sayinput\src
dotnet run --project Netor.Sayinput.Cli -c Debug --no-build -- --replay-wav ..\.tmp\moss\speech.wav --install .. --timeout 900
```

退出码：`0` 至少一段转写成功；`1` 切出段但全被过滤；`2` 参数或 WAV 文件错误；`3` 引擎失败或超时；`4` 一段都没切出（通常是 VAD 阈值或门控的问题，不能当通过）。

实际跑通的例子（4.86 秒样本，Vulkan 后端）：原文「今天下午三点开会，记得带上季度报告。」，加 `--polish Light` 整理为「今天下午3点开会，记得带上季度报告。」。

它不覆盖回填注入：那一步需要前台输入框。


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

## `preview-dreamstudio-body.ps1`

Windows 下从仓库根运行 `./scripts/preview-dreamstudio-body.ps1`，用现有 DreamStudio Release EXE 打开绛雪自然体型。预设在 `res/DreamStudio/JiangxueNatural/`，预览工作区在 `.tmp/DreamStudio/body13/JiangxueNatural/`，只补缺失文件；重要编辑请另存，不要只保留在 `.tmp`。不构建、不覆盖程序旁的 `data/`。

使用 `./scripts/preview-dreamstudio-body.ps1 -Review` 打开已保存的体型精修对照图目录，不依赖构建。无开关时仍启动磁盘上的 Release；若人物源码比 DLL 新，脚本会提醒可能看不到本轮改动。

## `preview-dreamstudio-mesh.ps1`

在仓库根运行 `./scripts/preview-dreamstudio-mesh.ps1`。默认只找 `.tmp/DreamStudio/mesh-review/result/` 中已有的 `02-Hairless.obj`、`01-NoOrnament.obj`、`00-Original.obj`，按此顺序打开；也可用 `-Path` 传入 1–8 个本机 OBJ 路径。使用已有 Release，不构建、不写角色工作区。文件只在本机；临时目录清理前请另存原件和清理版。

`-Workbench` 进入模型调参窗口，可显式另存及载入 `.shape.json` 参数预设，不写回原模型；`-Workbench -ReadOnly` 只看静态场景。两种已在 Windows x64 Release 验证。只接收一个本机 OBJ，未给 `-Path` 时优先取 Release 程序旁 `models/02-Hairless.obj`，没有时再取上述临时目录的同名文件，不自动换成其他版本。不带 `-Workbench` 仍打开原独立检查窗口。脚本不自动构建；新版入口源码比 DLL 更新时会拒绝启动工作台，避免旧程序忽略开关进入编辑模式。
