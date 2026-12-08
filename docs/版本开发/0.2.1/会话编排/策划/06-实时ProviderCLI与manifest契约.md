# 实时 Provider CLI 与 manifest 契约（6b 定稿）

（说明：分批编写，本批第 1 节，CLI 四命令由下一批补充）

## 1. manifest 能力声明

实时 Provider 与既有 ASR Provider 并列发现，manifest 位于各自独立分发目录 `speechs/<id>/manifest.json`，不复用 `speechs/mosslive/`。已裁定：

- MOSS：`id = moss-live-realtime`，目录 `speechs/moss-live-realtime/`，entry 程序集名 `MossLiveRealtime`。
- 千问：`id = qwen-realtime`，目录 `speechs/qwen-realtime/`，entry 程序集名 `QwenRealtime`。
- `version = 0.1.0`；`realtimeProtocolVersion = 1`（对应 realtime 双工协议 v1）。
- `runtimes` 首版先只登记 `win-x64`；其余四 RID 待发布矩阵调整后追加，字段结构不变。

字段名建议与理由（各一句话）：

- **`slot: "realtime"`**：沿用既有 manifest 的 `slot` 槽位机制（ASR 为 `"asr"`），主程序按槽位并列发现、互不混淆，无需新增发现通道。
- **`realtimeProtocolVersion`（顶层整数）**：与顶层 `manifestVersion` 平级、语义对齐（均为「契约版本」而非能力开关），主程序在启动子进程前即可据此拒绝协议不兼容的 Provider，取值即 realtime 双工协议 v1 的版本号 `1`。

entry 文件名与项目 AssemblyName 逐字一致（`MossLiveRealtime` / `QwenRealtime`），Windows 下追加 `.exe` 后缀，与既有 `Mosslive.exe` 风格一致。

### 1.1 MOSS-Live Realtime（`speechs/moss-live-realtime/manifest.json`）

```json
{
  "manifestVersion": 1,
  "id": "moss-live-realtime",
  "name": "MOSS-Live 实时对话",
  "description": "通过 WebSocket 实时双工会话进行语音对话：主程序采集上行，Provider 本地播放下行，字幕回传主程序",
  "version": "0.1.0",
  "slot": "realtime",
  "realtimeProtocolVersion": 1,
  "runtimes": [
    { "rid": "win-x64", "entry": "win-x64/MossLiveRealtime.exe" }
  ],
  "capabilities": {
    "duplex": true,
    "subtitles": true,
    "interruption": true,
    "toolCalls": true,
    "upstreamAudio": { "sampleRate": 16000, "channels": 1, "chunkMs": 40 },
    "downstreamPlayback": "local",
    "languages": ["zh", "en"]
  },
  "fields": [
    {
      "key": "endpoint",
      "label": "服务地址",
      "type": "string",
      "group": "连接",
      "order": 10,
      "required": true,
      "default": "wss://api.mosi.cn/v1/realtime",
      "placeholder": "wss://api.mosi.cn/v1/realtime",
      "help": "完整 WebSocket 地址；模型 ID 由下方字段自动附加",
      "constraints": { "pattern": "^wss?://.+", "minLength": 8, "maxLength": 512 }
    },
    {
      "key": "apiKey",
      "label": "API Key",
      "type": "string",
      "group": "连接",
      "order": 20,
      "required": true,
      "default": "",
      "placeholder": "sk-...",
      "help": "明文保存在本机配置文件",
      "constraints": { "minLength": 8, "maxLength": 512 }
    },
    {
      "key": "model",
      "label": "模型 ID",
      "type": "string",
      "group": "会话",
      "order": 10,
      "required": true,
      "default": "moss-live-1.0",
      "placeholder": "moss-live-1.0",
      "help": "必须是实时对话模型；点右侧按钮从服务端拉取",
      "choices": { "command": "models", "label": "拉取可用模型" },
      "constraints": { "pattern": "^[A-Za-z0-9][A-Za-z0-9.\\-]{1,63}$", "maxLength": 64 }
    },
    {
      "key": "voiceId",
      "label": "音色",
      "type": "string",
      "group": "会话",
      "order": 20,
      "required": true,
      "default": "",
      "placeholder": "点右侧按钮拉取，或直接输入音色 ID",
      "help": "供应商音色 ID，原样保存不做跨供应商映射；可手填后点校验",
      "choices": { "command": "voices", "label": "拉取音色" },
      "constraints": { "minLength": 1, "maxLength": 128 }
    },
    {
      "key": "instructions",
      "label": "会话指令",
      "type": "text",
      "group": "会话",
      "order": 30,
      "required": false,
      "default": "",
      "help": "助理模式 system 指令由主程序按会话注入；此处仅作供应商侧兜底覆盖，一般留空",
      "constraints": { "maxLength": 4000 }
    },
    {
      "key": "traceUpstream",
      "label": "记录上游报文",
      "type": "bool",
      "group": "高级",
      "order": 10,
      "required": false,
      "advanced": true,
      "default": false,
      "help": "开启后把上下行报文写入子进程 stderr（不含 API Key，不含音频帧），用于排查协议类报错"
    }
  ],
  "commands": [
    {
      "name": "models",
      "label": "拉取模型",
      "icon": "refresh",
      "description": "从服务端取回可用实时模型列表，填充模型 ID 下拉",
      "timeoutMs": 20000,
      "progress": "none",
      "showOutput": true,
      "args": []
    },
    {
      "name": "voices",
      "label": "拉取音色",
      "icon": "refresh",
      "description": "取回音色目录（动态拉取或有来源的官方静态目录），返回 voiceId、显示名与语言/变体",
      "timeoutMs": 20000,
      "progress": "none",
      "showOutput": true,
      "args": []
    },
    {
      "name": "voice-validate",
      "label": "校验音色",
      "icon": "info",
      "description": "在当前模型/配置上下文校验音色 ID 是否可用，优先无计费校验",
      "timeoutMs": 20000,
      "progress": "none",
      "showOutput": true,
      "args": ["--voice-id", "{value}"]
    },
    {
      "name": "test-connection",
      "label": "测试连接",
      "icon": "wifi",
      "description": "用当前配置真实建连一次并立即断开，验证地址与密钥",
      "timeoutMs": 15000,
      "progress": "none",
      "showOutput": true,
      "args": []
    },
    {
      "name": "test-conversation",
      "label": "测试对话",
      "icon": "play",
      "description": "执行最小实时双工测试（可能计费）：报告上下行音频、AI 回复文字、协议事件与本地试播结果",
      "timeoutMs": 60000,
      "progress": "none",
      "showOutput": true,
      "args": []
    }
  ]
}
```

### 1.2 Qwen Realtime（`speechs/qwen-realtime/manifest.json`）

```json
{
  "manifestVersion": 1,
  "id": "qwen-realtime",
  "name": "千问 Realtime 实时对话",
  "description": "通过 WebSocket 实时双工会话进行语音对话：主程序采集上行，Provider 本地播放下行，字幕回传主程序",
  "version": "0.1.0",
  "slot": "realtime",
  "realtimeProtocolVersion": 1,
  "runtimes": [
    { "rid": "win-x64", "entry": "win-x64/QwenRealtime.exe" }
  ],
  "capabilities": {
    "duplex": true,
    "subtitles": true,
    "interruption": true,
    "toolCalls": true,
    "upstreamAudio": { "sampleRate": 16000, "channels": 1, "chunkMs": 40 },
    "downstreamPlayback": "local",
    "languages": ["zh", "en"]
  },
  "fields": [
    {
      "key": "endpoint",
      "label": "服务地址",
      "type": "string",
      "group": "连接",
      "order": 10,
      "required": true,
      "default": "wss://dashscope.aliyuncs.com/api-ws/v1/realtime",
      "placeholder": "wss://dashscope.aliyuncs.com/api-ws/v1/realtime",
      "help": "完整 WebSocket 地址；模型 ID 由下方字段自动附加",
      "constraints": { "pattern": "^wss?://.+", "minLength": 8, "maxLength": 512 }
    },
    {
      "key": "apiKey",
      "label": "API Key",
      "type": "string",
      "group": "连接",
      "order": 20,
      "required": true,
      "default": "",
      "placeholder": "sk-...",
      "help": "明文保存在本机配置文件",
      "constraints": { "minLength": 8, "maxLength": 512 }
    },
    {
      "key": "model",
      "label": "模型 ID",
      "type": "string",
      "group": "会话",
      "order": 10,
      "required": true,
      "default": "qwen-omni-turbo-realtime",
      "placeholder": "qwen-omni-turbo-realtime",
      "help": "必须是 realtime 系列模型；点右侧按钮从服务端拉取，以拉取结果为准",
      "choices": { "command": "models", "label": "拉取可用模型" },
      "constraints": { "pattern": "^[A-Za-z0-9][A-Za-z0-9.\\-]{1,63}$", "maxLength": 64 }
    },
    {
      "key": "voiceId",
      "label": "音色",
      "type": "string",
      "group": "会话",
      "order": 20,
      "required": true,
      "default": "",
      "placeholder": "点右侧按钮拉取，或直接输入音色 ID",
      "help": "供应商音色 ID，原样保存不做跨供应商映射；可手填后点校验",
      "choices": { "command": "voices", "label": "拉取音色" },
      "constraints": { "minLength": 1, "maxLength": 128 }
    },
    {
      "key": "instructions",
      "label": "会话指令",
      "type": "text",
      "group": "会话",
      "order": 30,
      "required": false,
      "default": "",
      "help": "助理模式 system 指令由主程序按会话注入；此处仅作供应商侧兜底覆盖，一般留空",
      "constraints": { "maxLength": 4000 }
    },
    {
      "key": "traceUpstream",
      "label": "记录上游报文",
      "type": "bool",
      "group": "高级",
      "order": 10,
      "required": false,
      "advanced": true,
      "default": false,
      "help": "开启后把上下行报文写入子进程 stderr（不含 API Key，不含音频帧），用于排查协议类报错"
    }
  ],
  "commands": [
    {
      "name": "models",
      "label": "拉取模型",
      "icon": "refresh",
      "description": "从服务端取回可用实时模型列表，填充模型 ID 下拉",
      "timeoutMs": 20000,
      "progress": "none",
      "showOutput": true,
      "args": []
    },
    {
      "name": "voices",
      "label": "拉取音色",
      "icon": "refresh",
      "description": "取回音色目录（动态拉取或有来源的官方静态目录），返回 voiceId、显示名与语言/变体",
      "timeoutMs": 20000,
      "progress": "none",
      "showOutput": true,
      "args": []
    },
    {
      "name": "voice-validate",
      "label": "校验音色",
      "icon": "info",
      "description": "在当前模型/配置上下文校验音色 ID 是否可用，优先无计费校验",
      "timeoutMs": 20000,
      "progress": "none",
      "showOutput": true,
      "args": ["--voice-id", "{value}"]
    },
    {
      "name": "test-connection",
      "label": "测试连接",
      "icon": "wifi",
      "description": "用当前配置真实建连一次并立即断开，验证地址与密钥",
      "timeoutMs": 15000,
      "progress": "none",
      "showOutput": true,
      "args": []
    },
    {
      "name": "test-conversation",
      "label": "测试对话",
      "icon": "play",
      "description": "执行最小实时双工测试（可能计费）：报告上下行音频、AI 回复文字、协议事件与本地试播结果",
      "timeoutMs": 60000,
      "progress": "none",
      "showOutput": true,
      "args": []
    }
  ]
}
```

### 1.3 字段说明表

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `manifestVersion` | int | manifest 结构版本，沿用既有 ASR manifest 的 `1`，结构向后兼容 |
| `id` | string | Provider 唯一标识，即 `speechs/<id>/` 目录名；已裁定 `moss-live-realtime` / `qwen-realtime`，不复用 `mosslive` |
| `name` / `description` | string | 设置页展示名与说明，风格与既有 manifest 一致 |
| `version` | string | Provider 自身语义化版本，首版 `0.1.0` |
| `slot` | string | 槽位标识；`"realtime"` 为本契约新增取值，与 `"asr"` 并列发现，是 realtime 能力的首要标识 |
| `realtimeProtocolVersion` | int | 新增顶层字段：Provider 实现的 realtime 双工 IPC 协议版本，首版 `1`；主程序启动前校验，不匹配则拒绝加载并提示升级。仅 `slot="realtime"` 时必填，ASR manifest 不写此字段 |
| `runtimes` | array | RID → entry 映射；entry 文件名与 AssemblyName 逐字一致（`MossLiveRealtime` / `QwenRealtime`），首版只登记 `win-x64`，后续追加其余四 RID 不改结构 |
| `capabilities.duplex` | bool | 支持双向音频实时会话（区别于 ASR 单向上行） |
| `capabilities.subtitles` | bool | 通过 realtime IPC 回传用户/AI 字幕事件 |
| `capabilities.interruption` | bool | 支持用户说话打断 AI 播报（打断检测在上游/Provider，停播由 Provider 执行） |
| `capabilities.toolCalls` | bool | 支持上游模型工具调用事件转发给主程序执行（含内置 `hang_up`） |
| `capabilities.upstreamAudio` | object | 主程序经 IPC 上行的 PCM 格式：16 kHz、单声道、40 ms 分块，与既有采集链路一致 |
| `capabilities.downstreamPlayback` | string | 固定 `"local"`：下行音频由 Provider 本地设备解码播放，PCM 不跨 IPC（03 §4.1 边界） |
| `capabilities.languages` | array | 支持语言，沿用既有写法 |
| `fields[]` | array | 配置字段声明，结构（key/label/type/group/order/required/default/help/constraints/choices）与既有 ASR manifest 完全同构；`voiceId` 为 realtime 新增字段，`choices.command` 指向 CLI 命令 |
| `commands[]` | array | 设置页可触发的 CLI 命令声明，结构沿用既有 manifest；精确实参、输出 DTO 与退出码见第 2 节（下一批补充） |

与既有 ASR manifest 的差异仅限：`slot` 新增取值 `realtime`、新增顶层 `realtimeProtocolVersion`、`capabilities` 换为双工能力集（不再使用 `partial`/`streaming`）、新增 `voiceId` 字段与音色/对话测试命令；其余字段名、类型与约束写法逐字兼容，主程序解析器可复用。

## 2. CLI 命令定稿

五个命令（含保留的 `models`），命令名与第 1 节 manifest `commands[].name` 逐字一致，全部连字符：`models` / `voices` / `voice-validate` / `test-connection` / `test-conversation`。策划 03 §5 中的空格写法（`voice validate`、`test connection`、`test conversation`）自本节起统一映射为连字符形式，不再使用。

通用约定（沿用 [04-命令行与配置](../../../../参考资料/开发接口/语音供应商/04-命令行与配置.md)）：

- 调用形态 `<entry> <command> --config <绝对路径> [--<key> <值>]`；`--config` 必选、恒定附加，业务参数一律 `--key value`，无位置参数。
- CLI 模式不读 `stdin`；命令自带内部超时（小于 manifest `timeoutMs`），超时前自行收尾。
- `stdout` 只允许单行 UTF-8 JSON `{"ok":…,"message":…,"data":{…}}`，无 BOM、无日志、总量 ≤ 64 KiB；`ok` 与退出码一致（`0` ⇔ `true`），冲突以退出码为准。日志与诊断一律 `stderr`（显式 UTF-8 无 BOM 包装）。
- `data` 拍平为「键: 值」可展示的标量；候选值走 `data.choices`（`{value,label}` 数组，≤ 512 项）。`voiceId`、`model` 属非敏感标识，允许在 `data` 回显用于定位；密钥类一律禁止（见 §4.3）。

退出码（沿用既有 0/2/3 风格）：

| 退出码 | 含义 | 状态 |
| --- | --- | --- |
| `0` | 成功 | 沿用 |
| `2` | 参数错误：缺 `--config`/`--voice-id`、配置文件不存在或损坏、必填配置键缺失 | 沿用（配置不可用归入参数错，不另设码） |
| `3` | 协议错误：上游响应不符合供应商协议、握手报文无法解析（沿用既有 serve `ExitProtocol=3` 风格） | 沿用 |
| `4` | 连接失败：DNS 解析失败、TCP/WebSocket 建连被拒、超时、鉴权被拒（HTTP 401/403） | **建议新增，待确认**。理由：与「连上了但协议不对」（3）区分，设置页可提示「检查地址/密钥/网络后重试」而非报协议缺陷；且 04 §4 CLI 表已有 `4=网络失败`，语义基本对齐，仅需把鉴权拒绝明确并入 |
| `5` | 音色无效：连接与协议正常，但 `voiceId` 在当前模型上下文不可用 | **建议新增，待确认**。理由：音色无效是用户输入问题，混入 2 会与命令行参数错混淆、混入 3 会误导为协议缺陷；独立码让设置页精确提示「重新拉取或手填音色」。04 §4 现无此码，确认前落「其他→通用失败」分支，不阻塞 |

> 待确认差异：04 §4 的 CLI 表将 `3` 定义为「环境缺失」，与既有 serve 实践中 `3=协议错误` 不一致（04 自己也注明了该坑）。本节按用户裁定的 0/2/3 风格定稿为 `3=协议错`；realtime Provider 无本地模型下载，「环境缺失」场景基本不存在。是否同步修订 04 §4 的 CLI 退出码表，评审时一并裁定。

### 2.1 `models`（保留命令）

| 参数 | 必选 | 类型 | 说明 |
| --- | --- | --- | --- |
| `--config` | 是 | string | `config.json` 绝对路径，读取 `endpoint`/`apiKey` |

行为：从服务端拉取可用实时模型列表，填充 `model` 字段下拉（`choices.command = "models"`）。

成功（退出码 0）：

```json
{"ok":true,"message":"已取回 2 个可用模型","data":{"choices":[{"value":"moss-live-1.0","label":"MOSS-Live 1.0"},{"value":"moss-live-1.0-air","label":"MOSS-Live 1.0 Air"}]}}
```

失败（退出码 4，待确认）：

```json
{"ok":false,"message":"无法连接服务，请检查服务地址与网络后重试","data":{"stage":"connect"}}
```

### 2.2 `voices`

| 参数 | 必选 | 类型 | 说明 |
| --- | --- | --- | --- |
| `--config` | 是 | string | 读取 `endpoint`/`apiKey`/`model` |

行为：取回音色目录，填充 `voiceId` 下拉。支持动态拉取的走供应商 API；不支持的返回**有来源的官方静态目录**，`data.source` 标注 `"api"` 或 `"static"`，静态目录附 `catalogDate`（官方文档发布日期），不伪造供应商映射（策划 03 §5）。静态目录路径不联网，仍可成功。

成功（退出码 0，静态目录示例）：

```json
{"ok":true,"message":"已载入 4 个官方音色（静态目录）","data":{"source":"static","catalogDate":"2026-11-30","choices":[{"value":"longwan","label":"龙婉（女声·中文）"},{"value":"longcheng","label":"龙橙（男声·中文）"},{"value":"loongbella","label":"Bella（女声·英文）"},{"value":"loongstella","label":"Stella（女声·英文）"}]}}
```

失败（退出码 4，待确认；仅动态拉取路径可能失败）：

```json
{"ok":false,"message":"音色列表拉取失败，请检查网络后重试","data":{"stage":"fetch"}}
```

### 2.3 `voice-validate`

| 参数 | 必选 | 类型 | 说明 |
| --- | --- | --- | --- |
| `--config` | 是 | string | 读取 `endpoint`/`apiKey`/`model`，校验在当前模型上下文进行 |
| `--voice-id` | 是 | string | 待校验音色 ID，对应 manifest `args: ["--voice-id","{value}"]`；缺失或空串 → 退出码 2 |

行为：优先无计费校验（比对音色目录或供应商免费校验端点）；是否可能计费按策划 03 未决项 5 实测后在 `data.method` 标注（`catalog` / `api`）。

成功（退出码 0）：

```json
{"ok":true,"message":"音色在当前模型下可用","data":{"voiceId":"longwan","method":"catalog"}}
```

失败（退出码 5，待确认）：

```json
{"ok":false,"message":"音色 ID 不在当前模型的可用列表中，请重新拉取或核对官方文档","data":{"voiceId":"not-a-voice","reason":"not_found"}}
```

`--voice-id` 缺失（退出码 2）：

```json
{"ok":false,"message":"缺少 --voice-id 参数","data":{}}
```

### 2.4 `test-connection`

| 参数 | 必选 | 类型 | 说明 |
| --- | --- | --- | --- |
| `--config` | 是 | string | 读取 `endpoint`/`apiKey` |

行为：用当前配置真实建连一次（WebSocket 握手 + 鉴权）并立即断开；不创建会话、不发送音频、不产生模型计费。

成功（退出码 0）：

```json
{"ok":true,"message":"连接成功，握手耗时 128 ms","data":{"latencyMs":128}}
```

失败（退出码 4，待确认；鉴权拒绝示例）：

```json
{"ok":false,"message":"服务拒绝了鉴权，请核对 API Key","data":{"stage":"auth","httpStatus":401}}
```

### 2.5 `test-conversation`

| 参数 | 必选 | 类型 | 说明 |
| --- | --- | --- | --- |
| `--config` | 是 | string | 读取全部会话配置（`endpoint`/`apiKey`/`model`/`voiceId`/`instructions`） |

行为：执行最小实时双工测试，**可能计费**（manifest description 已标注）：上行一小段固定测试音频，等待一轮 AI 回复，随后主动关闭会话。下行音频在 Provider 本地设备直接试播，**与 serve 共用同一播放实现**（策划 03 §5）。内部超时须小于 manifest `timeoutMs = 60000` 并自行收尾（04 §5：主进程退出不终止 CLI）。

成功（退出码 0；`data` 拍平，`aiText` 截断至 500 字符以内，事件计数拍平为字符串以满足 64 KiB 与「嵌套不展开」约束）：

```json
{"ok":true,"message":"测试对话完成，AI 已回复并本地试播","data":{"upstreamMs":1600,"downstreamMs":3200,"aiText":"你好，我是实时语音助理，测试收到。","events":"session.created, response.audio.delta×80, response.done","played":true,"playedDurationMs":3180,"deviceName":"扬声器 (Realtek Audio)","droppedFrames":0}}
```

失败（退出码 3，协议错示例）：

```json
{"ok":false,"message":"上游返回了无法识别的会话事件，协议可能不兼容","data":{"stage":"session","lastEvent":"unknown.error"}}
```

播放报告字段定义见 §3.2；连接失败走建议码 4（待确认）。

## 3. serve 模式与试播报告

### 3.1 serve 模式

- 命令行 `<entry> serve --config <绝对路径>`；`serve` 为保留命令名，不得被 CLI 命令占用（04 §1）。
- `stdout` 约束与既有 ASR serve 同级但**协议不同**：只允许二进制帧，帧格式、会话标识、背压、打断、挂断与 EOF 语义**一律引用 [realtime 双工协议 v1](../../../../参考资料/开发接口/语音供应商/05-realtime双工协议.md)**，本节不重抄；不得复用或静默扩展 ASR stdio 帧协议。
- 日志、诊断、`traceUpstream` 报文一律 `stderr`（UTF-8 无 BOM，单次 ≤ 1 MiB 字符数）；`stdout` 出现任何文本即判协议违规。
- serve 退出码不参与主进程判定（04 §4：主进程只看 `stdout` EOF 与 `ProcessState`）；协议错误以非 0 退出沿用既有 `ExitProtocol=3` 风格，仅作日志诊断参考。
- 下行音频由 Provider 进程内解码/重采样并本地播放，PCM 不跨 IPC；主程序只持有麦克风（03 §4.1 边界）。

### 3.2 test-conversation 本地播放报告字段（建议，待确认）

`data` 中与播放相关的拍平字段建议如下，供设置页以「键: 值」直接展示：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `played` | bool | 是否实际播出下行音频（收到音频且播放设备成功输出） |
| `playedDurationMs` | int | 实际播放时长（毫秒），以播放回调 consumed 样本数折算，非收包时长 |
| `deviceName` | string | 实际使用的播放设备名（系统默认设备）；仅设备名，不含设备实例 ID 等可能含用户名的路径 |
| `droppedFrames` | int | 播放侧丢弃的下行帧数（打断清队列、队列溢出、迟到帧），0 表示无丢弃 |
| `firstFrameLatencyMs` | int | 首个下行音频帧到达 → 首样本播出的延迟，用于直观判断链路时延 |
| `playbackSampleRate` | int | 本地播放实际采样率（重采样后），排查设备兼容问题 |

判定建议（待确认）：`ok` 以**会话是否完成**为准；收到下行音频但播放失败时 `ok=true`、`played=false`，`message` 说明「会话正常但本地播放失败，请检查输出设备」，避免把设备问题误报为供应商问题。若一帧下行音频都未收到，按协议错（3）或上游返回内容判断。

## 4. 兼容性

### 4.1 既有 ASR CLI 不变

- `mosslive`、`qianwen-asr` 的既有命令、stdout/stderr 契约、退出码与 serve stdio 帧协议全部保持原样，本契约不追溯修改。
- `models` 为双方共有的保留命令名，各自实现、各自输出；主程序按各自 manifest `commands[]` 路由，不建全局命令硬编码表。
- 新增四命令（`voices` / `voice-validate` / `test-connection` / `test-conversation`）**仅由 `slot="realtime"` 的 Provider 提供**；ASR Provider 不实现，主程序也不得对 ASR Provider 发起这些命令。

### 4.2 已知差异与待确认项

1. 退出码 `4` / `5` 为建议新增（§2），确认前 realtime CLI 对相应失败可暂落既有码（连接失败按 04 §4 已有 `4=网络失败` 展示；音色无效暂落 `2` 并在 `message` 说明），确认后切换。
2. 04 §1 注明「桌面端当前固定传空参数集（`ProviderCliRunner` 收到 `arguments` 恒为 `null`）」，而本契约 `voice-validate` 需要 `--voice-id {value}` 实参。**待确认**：`ProviderCliRunner` 需支持 manifest `args` 的 `{value}` 占位替换；改造前 `voice-validate` 可降级从 `config.json` 的 `voiceId` 读取（设置页执行前已落盘草稿，语义等价）。二选一由评审裁定，不影响本文其余契约。
3. `test-conversation` 的最小计费行为、音色校验是否免费，沿用策划 03 未决项 4/5，官方核验与账号实测后回填 `data.method` 与 manifest description。

### 4.3 stderr 脱敏规则

- `stderr`、`message`、`data` 一律不得出现 API Key、Token、`Authorization` 请求头原文（04 §8）；排障只打「已配置 / 未配置」「长度 N」类元信息。
- 确需引用凭据形态定位问题时统一掩码：仅保留识别前缀，其余以 `***` 代替（如 `sk-***`、`Bearer ***`）；覆盖 `Bearer`、`api[_-]?key`、`token`、`sk-` 四类形态。
- `traceUpstream` 开启时写入 stderr 的上下行报文不含 API Key、不含音频帧（manifest 字段 help 已承诺）；建连 URL 若含 query 凭据，输出前剥离 query 只留 scheme+host+path。
- 主进程侧正则脱敏只是展示兜底，**不能依赖**：Provider 必须在写出前自行脱敏，敏感内容不得离开子进程。
- 主进程侧正则脱敏只是展示兑底，**不能依赖**：Provider 必须在写出前自行脱敏，敏感内容不得离开子进程。

## 5. 技术总监裁定（2026-12-08，6b 定稿）

1. **退出码 4/5 采纳**：4=连接失败（含鉴权拒绝），5=音色无效；与既有 0/2/3 并列。依据：设置页需区分「检查地址/密钥」与「重拉音色」两类用户动作；04 §4 已有 4=网络失败语义对齐。
2. **04 §4 退出码表修订**：属跨功能公共契约文档变更，本轮不改 04 正文；差异已在 §2 登记，待后续公共契约修订轮同步（不阻塞 realtime 实施，realtime 以本契约为准）。
3. **voice-validate 实参**：采降级方案——从 config.json 的 voiceId 读取（设置页执行前已落盘草稿）；ProviderCliRunner 的 {value} 占位替换改造归步骤 9 评审，本轮不改主程序。manifest 的 args 声明保留（前向兼容），Provider 实现同时支持 --voice-id 与 config 回退。
4. **播放报告字段（§3.2）采纳**：played/playedDurationMs/deviceName/droppedFrames/firstFrameLatencyMs/playbackSampleRate 六字段定为 v1 报告字段；判定口径采纳：会话完成即 ok=true，设备问题 played=false 不误报供应商问题。
5. **命令名连字符形式定稿**：策划 03 的空格写法自本契约起统一映射为连字符，后续实现与测试以本契约为准。
6. **计费/免费校验实测项**：维持策划 03 未决项 4/5，归 1c 真实连接实测，不阻塞离线实现与模拟测试。

## 变更记录

2026-12-08：icon 对齐既有白名单（voice-validate→info、test-conversation→play）；model pattern 允许大写；args 形态澄清为字符串数组（与既有 ASR manifest 一致），JsonElement 承载，强类型消费归步骤 9