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
      "constraints": { "pattern": "^[a-z0-9][a-z0-9.\\-]{1,63}$", "maxLength": 64 }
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
      "icon": "check",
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
      "icon": "chat",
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
      "constraints": { "pattern": "^[a-z0-9][a-z0-9.\\-]{1,63}$", "maxLength": 64 }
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
      "icon": "check",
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
      "icon": "chat",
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