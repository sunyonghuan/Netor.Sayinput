# 语音供应商适配子进程开发规范

面向**编写 provider 子进程的人**（可为本仓库之外、可用任意语言实现的第三方）。本目录是 provider 接入契约的唯一依据，口径是**主进程当前的真实行为**，不是设计意图。

## 1. 接入模型
主进程不认识任何供应商协议。听写 Provider 按 `speechs/<id>/manifest.json` 拉起并读写 ASR stdio v2；助理实时 Provider 使用独立的 [realtime 双工协议 v1](./05-realtime双工协议.md)，二者共享发现与 CLI 边界，不共享会话生命周期。
主进程不认识任何供应商协议，它只做一件事：按 `speechs/<id>/manifest.json` 找到当前平台的可执行文件，把它当子进程拉起来，然后读写它的 `stdin` / `stdout`。

```mermaid
flowchart LR
    A["主进程"] -- "0x01 SessionStart" --> B["provider 子进程"]
    A -- "0x02 AudioChunk（PCM）" --> B
    B -- "0x82 Partial" --> A
    B -- "0x83 Final" --> A
    B -- "0x85 Closed" --> A
    A -- "stdin" --> B
    B -- "stdout" --> A
    C["供应商云服务"] -. "HTTP / WebSocket" .- B
```

由此得到两个直接结论：

1. **与实现语言无关**。主进程不加载程序集、不调用导出函数、不做 FFI，只认一个原生可执行文件 + 进程标准流。任何语言只要能产出单文件原生可执行体并读写 stdin/stdout，都能接入。
2. **主进程不为任何供应商写代码分支**。能力差异全部通过 `manifest.json` 声明表达；声明之外的行为差异属于缺陷。

主进程只在**安装目录**的 `speechs/` 下扫描 `<id>/manifest.json`；用户数据目录不是搜索路径。自建 provider 如何被程序发现、开发期怎么调试，见 [01 §1.1](./01-接入与产物.md)。

## 2. 必须提供的三件套

| 件 | 路径 | 必需 | 说明 |
| --- | --- | --- | --- |
| 自我描述 | `speechs/<id>/manifest.json` | 是 | 手写，入库；不生成、不探测 |
| 可执行体 | `speechs/<id>/<rid>/<段名>(.exe)` | 是 | 每个目标 RID 一份，单文件原生可执行 |
| 一次性命令 | 可执行体的子命令 | 否 | 设置页按钮，如「测试连接」「拉取模型」 |

## 3. 文档索引

| 文档 | 内容 | 读者 |
| --- | --- | --- |
| [01-接入与产物](./01-接入与产物.md) | 主进程如何发现 provider、目录结构、命名规则、产物校验、跨语言可行性、构建与自检 | 首次接入 |
| [02-manifest规范](./02-manifest规范.md) | manifest 全部字段、取值、校验规则、完整示例 | 写 manifest |
| [03-stdio帧协议](./03-stdio帧协议.md) | 帧格式、帧类型、载荷、时序、状态机、背压、进程生命周期、最小骨架 | 写 serve 循环 |
| [04-命令行与配置](./04-命令行与配置.md) | CLI 模式契约、stdout/stderr/退出码、`config.json` | 写 CLI 命令与配置加载 |
| [05-realtime双工协议](./05-realtime双工协议.md) | 助理模式的独立实时会话标识、双向音频、字幕、工具、播放回执、挂断和 realtime IPC v1 | 写实时 Provider；不改变 ASR v2 |

实时 Provider 先读 05，再按相同发现、manifest、CLI 和配置边界实施；03 仅适用于听写 ASR。本文其余“协议速查”和“当前真实行为”描述的是 ASR v2，不能当作 realtime 已实现行为。
阅读顺序：01 → 02 → 03 → 04，实时 Provider 加读 05。只想核实某个字段取值时，直接查 02 的字段表。

**可跳读**：只想把现成 provider 跑起来，看 01 §1.1 与 01 §3 就够；从零写一个则需要 02 + 03 全篇；写实时 Provider 则以 05 为主。

## 4. 协议速查

| 项 | 值 |
| --- | --- |
| 桥接协议版本 | `2` |
| manifest 结构版本 | `1` |
| 传输 | 匿名管道，同机父子进程，`stdin` / `stdout` |
| 帧头 | 1 字节类型 + 4 字节**小端**载荷长度（仅载荷） |
| 载荷上限 | 1 MiB（`1048576`）；超限即协议错误，不得尝试分配 |
| 音频格式 | 16 kHz / 单声道 / `pcm_s16le` / 每帧 40 ms（1280 字节），不协商 |
| 文本编码 | JSON 一律 UTF-8 无 BOM，键名小驼峰 |
| 诊断通道 | `stderr`，自由文本，永不解析为帧 |
| 配置传递 | 命令行 `--config <绝对路径>`，协议内不传配置 |
| 目标 RID | `win-x64`、`osx-x64`、`osx-arm64`、`linux-x64`、`linux-arm64` |

## 5. 与设计文档的差异（必须读）

[构架重构/策划/03](../../../版本开发/0.2.0/构架重构/策划/03-stdio桥接契约.md)、[05](../../../版本开发/0.2.0/构架重构/策划/05-语音供应商manifest与CLI契约.md) 是设计决策记录。两者与本目录冲突时，**以本目录为准**，差异如下：

| # | 设计文档表述 | 主进程真实行为 | 对 provider 的影响 |
| --- | --- | --- | --- |
| 1 | `capabilities.partial` 可为 `snapshot` / `delta` / `none` | 只按**覆盖式**处理 `Partial`（`text` 整条替换该段），不累加、不校验 `seq` | **必须声明 `snapshot`**。声明 `delta` 会把文本覆盖成碎片 |
| 2 | `delta` 模式 `seq` 缺口回 `Failed(1008)` | 主进程不产生 `1008`，也不校验 `seq` | `seq` 仍须如实递增，但不要指望主进程代你发现跳号 |
| 3 | 主进程每 5 s 发 `Ping`，连续 3 次无 `Pong` 判卡死 | 主进程**当前不发** `Ping`，也不判定 `Pong` 缺失 | 仍须实现 `Ping → Pong`，但不要依赖它探活 |
| 4 | 子进程 15 s 无上行帧回 `Closed(timeout)` | 保留：这是**子进程侧**义务，`qianwen-asr` / `mosslive` 均实现 | 必须实现，否则断流后连接会一直挂着 |
| 5 | 主进程收到 `Ready` 后才发 `AudioChunk` | 主进程发出 `SessionStart` 后**立即**开始推音频，不等 `Ready` | 必须在 `Ready` 之前有界缓存音频，不得丢弃开头 |
| 6 | `Ready` 载荷含 `sessionId` / `upstream` / `engine` | 主进程只用来标记状态，**不解析**载荷 | 仍须携带 `sessionId`，否则后续排障无据可依 |
| 7 | `capabilities` 缺失应判「声明不完整」 | 缺失时按默认值补齐且**能通过校验** | 仍应显式写全，默认值会掩盖能力误配 |
| 7 | `capabilities` 缺失应判「声明不完整」 | 解析层总是补上完整的默认对象，校验器**永远看不到 null 或空集**，所以整条「声明不完整」规则实际上不会触发 | 省略 `capabilities` 不会报错，而是静默变成 `partial=none` + `streaming=true`——典型的「能跑但没实时草稿」 |
| 9 | `hotwords` 最多 200 条、每条 ≤ 32 字符 | 主进程**不裁剪**，原样下传 | 子进程必须自行截断，超限值可能导致上游报错 |
| 10 | `SessionStart.persona` 透传人格 | 主进程当前**从不发送**该字段 | 收到时才处理，缺失按「无」处理 |
| 11 | `commands[].showOutput` 控制完成后是否展示 `message` 与 `data` | 主进程**不读该字段**，命令结果总是展示 | 写了也隐藏不了；别用它承载「静默命令」的语义 |
| 12 | `commands[].args` 执行前弹窗收集，作为 `--<key> <value>` 传入 | 桌面端**固定传空参数集**，`args` 声明不产生任何入参 | 声明了也拿不到值。需要参数就拆成独立命令，或从 `config.json` 读 |
| 13 | `capabilities.languages` 供设置页生成语言候选 | 主进程**不读该字段**；语言候选只来自供应商自己声明的 `fields[]` | 想让用户选语言，必须在 `fields[]` 里声明一个语言字段（`enum` 或 `choices`） |
| 14 | `Final.confidence` 低于阈值由主进程过滤 | 主进程**忽略** `confidence`，低分值不会被丢弃 | 要过滤就在子进程内做；文本为空仍按「没听清」处理 |
| 15 | `Failed.code` / `recoverable`、`Closed.reason` 决定主进程后续动作 | 主进程**只展示 `Failed.message`**，三者都不参与分支 | 排障信息只能靠 `message` 与 `stderr` 传达，`message` 必须自己写清 |
| 16 | `capabilities.audio` 缺失即判声明不完整 | 同上：`audio` 缺失会被 `new ProviderAudioFormat()` 补齐，`audio` 三项永远为正 | 写不全不会再报错，能力误配只能自己核对 |
| 17 | 主进程退出时终止在运行的 CLI 进程树 | `ProviderCliRunner` 没有退出钩子，主进程退出后 CLI 子进程可能继续运行 | 命令必须自带内部超时并在超时前收尾；不要拉起需要人工清理的长驻子进程 |
| 18 | `stderr` 累计上限 1 MiB | 实际按**字符数**累加（`line.Length`），中文行会更早触顶 | 正常诊断远低于上限；不要把大段报文长期刷到 `stderr` |
| 19 | 崩溃后无固定次数上限的自动重启循环 | 真正生效的是「下一次预热/转写重新拉起」；`TryRestartAsync` 的 5 次退避重启当前**没有生产调用点** | 别指望主进程自动重启；子进程崩溃后等下一次会话自行恢复 |

## 6. 全局硬性约束

违反任一条即视为实现缺陷。

1. `serve` 模式 `stdout` **只允许**二进制帧；任何日志、异常、库输出必须走 `stderr`。
2. CLI 模式 `stdout` **只允许**单行结果 JSON；两种模式的输出不得混用。
3. 每帧写完**立即 flush**；攒批等于凭空增加延迟。
4. 底层网络连接必须 `NoDelay = true`。
5. 读写各用独立任务；禁止持写锁等读，避免双向缓冲满导致死锁。
6. 读到 `length` 先校验上限再分配内存。
7. 任何输出（`stderr`、`Failed.message`、JSON）**不得包含配置值、Token、请求头**。
8. 写盘必须原子（临时文件 + 原子替换）。
9. 不记录原始音频与识别文本全文。
10. `SessionEnd` 之后必须把已上送音频的上游终稿等齐再发 `Closed`，不得提前收口。
11. `stderr` 必须按 **UTF-8 无 BOM** 输出。主进程按 UTF-8 解码，Windows 中文环境默认输出编码是 GBK，直接 `Console.Error.WriteLine` 中文会变成乱码（实测已现）。
12. CLI 模式**不要读 `stdin`**。主进程不重定向它，读下去只会等到命令超时。
13. Linux / macOS 产物必须带可执行位（`0755`）。校验只看文件头，权限不对会在启动那一刻才失败。

## 7. 故障对照表

从「现象」反查「漏了什么」。下表每一条都是实际发生过的失败模式。

| 现象 | 根因 | 去查 |
| --- | --- | --- |
| 设置页根本没有这家供应商 | 目录不在 `<安装目录>/speechs/` 下，或目录名 ≠ `id` | 01 §1.1 |
| 列表里有，但灰显「不支持当前系统」 | `runtimes` 缺当前 RID，或 `entry` 首段不等于 `rid` | 02 §2 |
| 「缺少可执行文件」 | 只在仓库里有 manifest，没发布当前 RID 的产物 | 01 §5 |
| 「入口不是 Native AOT 产物」 | 同目录残留 `*.dll` / `*.deps.json` / `hostfxr*`，或文件头不是原生格式 | 01 §3 |
| 启动就失败，日志说等就绪超时 30 s | 只发了 `Ready` 没发 `ProcessState(ready)` | 03 §4.1 |
| 报「不可用：…」且 `message` 里是配置问题 | 子进程发的是 `ProcessState(unavailable)` | 04 §7 |
| 报「不可用：缺少配置文件」 | 从未在设置页选中过该 provider，`config.json` 还没生成 | 04 §6.2 |
| 能连上，但每句都是「没听清」 | 文本帧在 `SessionStart` 之前发出，被清通道丢掉了 | 03 §5 |
| 第一句正常，之后每句都「没听清」 | 子进程在 `Closed` 后自己退出了进程，或根本没回 `Closed` 就把会话停在那里 | 03 §6 |
| 草稿一帧一帧被覆盖成碎片 | 上游给的是增量，却声明了 `snapshot` 并把增量直接当 `text` 发 | 02 §3 |
| 面板一直无草稿，但终稿正常 | `partial=none`，或 `capabilities` 整个省略了 | 02 §3 |
| 尾字被丢，终稿少半句 | `SessionEnd` 后没补 800 ms 尾静音就收口 | 03 §7 |
| `stderr` 中文乱码 | 没显式把标准错误包成 UTF-8；Windows 默认 GBK | 04 §3 |
| 命令按钮一直转圈，最后超时 | 命令读了 `stdin`，主进程没有重定向它 | 04 §1 |
| 测试连接报成功，去说话却报错 | 只验了握手就返回 `ok:true`，没真的送音频并等 `task-finished` | 04 §2 |
| 设置页选不到菜单里应有的模型 | 声明了 `choices` 但命令没输出 `data.choices`，或 `choices.command` 拼错 | 04 §2.1 |
| 保存配置后子进程没换配置 | 引擎不是 `provider`，或表单没载入（没打开过供应商卡片） | 04 §5 |
| 明明产出了产物，设置页却不变 | 扫描只在启动时发生，没重启程序 | 01 §1.1 |

排障第一步永远是看主进程日志里子进程 `stderr` 的原话。日志位置：

| 内容 | 位置 |
| --- | --- |
| 主进程日志 | `<用户数据目录>/logs/app-YYYY-MM-DD.log`，Windows 为 `%LocalAppData%\Sayinput\logs\` |
| 子进程 `stderr` | 平时是 Debug 级，**默认不写盘**；会话失败或出现 `Failed` 帧时，最近 20 行会被提升成一条 Warning 写进主日志 |

所以子进程 `stderr` 里的诊断不是白写的：平时看不到，但一出错就全量浮出。写的时候尽量带上你以为是现场的那几项（上游返回码、模型 ID、帧计数），不要只写「失败」。

## 8. 工具来源契约（IAiToolProvider）

- **接口**：`Netor.Sayinput.Application.Tools.IAiToolProvider`，只有一个属性 `IReadOnlyList<IAiTool> Tools`，语义是「本来源提供的全部工具」；空列表合法。
- **汇总方式**：`AiToolRegistry` 构造时接收 `IEnumerable<IAiToolProvider>`，把各来源的工具合并后按名称 Ordinal 建索引；跨来源重名同样抛 `InvalidOperationException`。注册表与 `AiToolDispatcher` 不感知来源。
- **内置实现**：只有 `BuiltinToolProvider`，仅提供 `hang_up`（`HangUpTool` 单例）。本阶段不新增其他工具，也不做插件加载。
- **将来插件接入**：实现 `IAiToolProvider`，返回插件自带的工具实例，在 `CompositionRoot` 登记为 `IAiToolProvider` 单例即可；注册表、调度器、编排器均不用改。
- **不做的事**：不做目录扫描，不做程序集加载，不用反射；来源只能由组合根显式登记（与语音供应商的 `speechs/` 子进程目录扫描是两套机制，互不混用）。
- **测试**：`BuiltinToolProviderTests`（仅含 hang_up、描述一致、多来源汇总、跨来源重名拒绝）。