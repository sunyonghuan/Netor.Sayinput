# 供应商 manifest 与 CLI 契约

`speechs/` 下每个适配子进程的自我描述文件，以及主程序调用其一次性命令的契约。**本文件与 [03-stdio桥接契约](./03-stdio桥接契约.md) 共同构成两端实现的全部依据。**

一个适配子进程要接入主程序，只需提供 `speechs/<id>/` 目录：`manifest.json` + 该平台可执行文件。**主程序不为任何供应商写代码分支。**

| 项 | 值 |
| --- | --- |
| manifest 结构版本 | `1` |
| 文件名 | `manifest.json`，UTF-8 无 BOM，严格 JSON（不允许注释与尾随逗号） |
| 用途 | 供应商发现、设置页渲染、能力声明、命令声明 |
| 配置存放 | `<用户数据目录>/providers/<id>/config.json`，明文扁平 map |

```text
speechs/
├─ README.md
└─ qwen3-cloud-asr/                 ← 目录名须等于 manifest.id
   ├─ manifest.json                 ← 入库全量；发布时按 RID 裁剪（§9）
   ├─ win-x64/
   │  └─ Qwen3CloudAsr.exe            ← 自包含 Native AOT 单文件；文件名 = id 的段名
   ├─ osx-arm64/
   │  └─ Qwen3CloudAsr
   └─ linux-x64/
      └─ Qwen3CloudAsr
```

```text
<用户数据目录>/providers/
├─ qwen3-cloud-asr/
│  └─ config.json               ← 运行时生成，不入仓库
└─ qwen3-local-gguf/
   └─ config.json
```

`<用户数据目录>` 见 07 §1.2（Windows 为 `%LocalAppData%\Sayinput`）。`speechs/` 随程序发布，只读；`providers/` 用户可写。

**按 RID 分子目录是硬要求**：`entry` 必须带一层 RID 子目录，只写文件名会把五个平台的产物全挤进同一层。分子目录后每个 RID 自成一包，发布时只复制当前 RID 的那一个子目录（§9.2）。

## 2. 主程序如何使用 manifest

```mermaid
flowchart TD
    A["扫描 speechs/*/manifest.json"] --> B["解析为 ProviderDescriptor"]
    B --> C["校验（§8）"]
    C -->|失败| D["标记不可用 + 原因，设置页可见"]
    C -->|通过| E["注册为可用 provider"]
    E --> F["fields → 表单控件"]
    E --> G["commands → 命令按钮"]
    E --> H["capabilities → 运行期分支"]
    H --> H1["partial：快照 / 增量 / 无"]
    H --> H2["languages：语言下拉候选"]
    E --> I["runtimes → 拼出 &lt;id&gt;/&lt;rid&gt;/&lt;entry&gt;"]
```

主程序**不**在启动时执行子进程来探测能力（不跑 `--version`、不做 `--describe`），也不做运行期 schema 协商（02 §9 D9）。

但「不做探测」不等于「不校验」。既然无法在运行期问子进程，一致性就必须提前到构建期：manifest 手写，构建期测试比对它与子进程源码（§8），发布脚本再从产物侧校验一遍（§9）。仅靠「同源发布」并不能保证同步 —— 同源只是同一个目录，不是同一份事实。

## 3. manifest 结构

### 3.1 顶层字段

| 字段 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- |
| `manifestVersion` | Int | 是 | 结构版本，当前固定 `1`。主程序不认识的更高值：仍解析已知字段，未知字段保留 |
| `id` | String | 是 | 供应商唯一标识，`^[a-z0-9][a-z0-9-]{1,48}$`，**必须等于目录名** |
| `name` | String | 是 | 展示名，≤ 32 字符 |
| `description` | String | 否 | 一句话说明，≤ 120 字符，展示在设置页卡片副标题 |
| `version` | String | 是 | 供应商自身版本，建议语义化版本 |
| `slot` | String | 是 | 能力槽位：`asr`（首版唯一启用） |
| `runtimes` | Object[] | 是 | 平台与入口清单，见 §3.2 |
| `capabilities` | Object | 是 | 能力声明，见 §4 |
| `fields` | Object[] | 是 | 配置字段声明，见 §5；可为空数组 |
| `commands` | Object[] | 否 | 命令声明，见 §6；缺省为空 |

### 3.2 `runtimes`

```json
"runtimes": [
  { "rid": "win-x64",   "entry": "win-x64/Qwen3CloudAsr.exe" },
  { "rid": "osx-arm64", "entry": "osx-arm64/Qwen3CloudAsr" },
  { "rid": "linux-x64", "entry": "linux-x64/Qwen3CloudAsr" }
]
```

| 字段 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- |
| `rid` | String | 是 | 目标 RID，取值限定：`win-x64`、`osx-x64`、`osx-arm64`、`linux-x64`、`linux-arm64` |
| `entry` | String | 是 | 相对 `speechs/<id>/` 的路径，**首段必须等于本条 `rid`**，形如 `<rid>/<段名>(.exe)` |

- 同一 `rid` 重复出现：取第一条，记诊断。
- 当前平台不在 `runtimes` 中：provider 在设置页可见但灰显，标注「不支持当前系统」，不可选中、不可运行。
- `entry` 必须落在 `speechs/<id>/<rid>/` 之内：拒绝 `..`、拒绝绝对路径、拒绝符号链接逃逸（§8 校验第 6 条）。
- 目录内的可执行文件一律为**自包含 Native AOT 单文件**，不附带托管运行时与程序集（02 §9 D8）。`speechs/` 下不存在 `hostfxr`、`*.dll` 依赖链。
- 入库 manifest 保留全部 RID；发布产物只保留当前 RID 一条（§9.2 裁剪）。因此**产物里的 `runtimes` 是入库文件的真子集**，不是改写语义。

#### 3.2.1 可执行体文件名（段名）

文件名不得写死为 `provider`，而是由 `id` 推导：**按 `-` 分段，每段首字母大写后直接拼接**，Windows 加 `.exe`（PowerShell 与 C# 测试内各自实现同一规则）。

| `id` | 可执行体名（Linux / macOS） | Windows |
| --- | --- | --- |
| `echo` | `Echo` | `Echo.exe` |
| `mosslive` | `Mosslive` | `Mosslive.exe` |
| `qianwen-asr` | `QianwenAsr` | `QianwenAsr.exe` |

- 这条规则与工程名推导（`Netor.Sayinput.Providers.<段名>`）是**同一个变换**，只保留一份实现思路：`scripts/release.ps1`、`scripts/dev-providers.ps1`、`scripts/debug.ps1` 均调用 `Get-ProviderExecutableName`，不得内联字符串。
- 子进程 csproj 的 `AssemblyName` 必须等于该段名（否则 publish 产出的文件名对不上，脚本发布后直接报「未产出」）。
- `.gitignore` 用 `speechs/*/*/*` 忽略整个 RID 子目录，不依赖具体文件名。

## 4. `capabilities`

```json
"capabilities": {
  "partial": "snapshot",
  "streaming": true,
  "audio": { "sampleRate": 16000, "channels": 1, "chunkMs": 40 },
  "languages": ["zh", "en"]
}
```

| 字段 | 类型 | 必填 | 默认 | 说明 |
| --- | --- | --- | --- | --- |
| `partial` | String | 是 | — | `snapshot` / `delta` / `none`，语义见 03 §5.5 |
| `streaming` | Boolean | 否 | `true` | 是否支持边录边出文本；`false` 时主进程只在 `Final` 更新面板 |
| `audio.sampleRate` | Int | 否 | `16000` | **仅供展示与兼容提示**：主程序恒定上送 16 kHz，差异由子进程内部转换 |
| `audio.channels` | Int | 否 | `1` | 同上 |
| `audio.chunkMs` | Int | 否 | `40` | 同上 |
| `languages` | String[] | 否 | `["zh"]` | BCP-47 候选，设置页据此生成语言下拉 |

`capabilities.audio` **不改变主程序行为**。它的唯一用途是：设置页显示「本供应商期望 16 kHz / 40 ms」（声明值与主程序一致时显示为正常，不一致时显示提示，说明子进程会内部转换）。02 §9 D7 已裁决主程序恒定上行为 `16000 / 1 / pcm_s16le / 40 ms`。

主程序遇到不认识的 `partial` 取值：按 `none` 处理，记诊断，provider 仍可用。

## 5. `fields`（配置字段声明）

```json
"fields": [
  {
    "key": "endpoint",
    "label": "服务地址",
    "type": "string",
    "group": "连接",
    "order": 10,
    "required": true,
    "default": "",
    "placeholder": "wss://asr.example.com/v1/stream",
    "help": "完整的 WebSocket 地址，含协议与路径",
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
    "help": "明文保存在本机配置文件"
  }
]
```

### 5.1 字段属性

| 字段 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- |
| `key` | String | 是 | 配置键，`^[a-zA-Z][a-zA-Z0-9]{0,49}$`；全局唯一（同一 manifest 内） |
| `label` | String | 是 | 控件标签，≤ 24 字符 |
| `type` | String | 是 | 见 §5.2 |
| `group` | String | 否 | 分组标题；同组字段渲染在一起，缺省归入「通用」 |
| `order` | Int | 否 | 组内排序，升序，缺省按声明顺序 |
| `required` | Boolean | 否 | 默认 `false`；保存时强制非空 |
| `default` | 任意 | 否 | 默认值；类型须与 `type` 一致。缺省时：`string`/`text`/`path` 为 `""`，`int` 为 `0`，`bool` 为 `false`，`enum` 取首个选项，`list` 为 `[]` |
| `placeholder` | String | 否 | 输入框水印，仅对 `string`/`text`/`int`/`path` 有效 |
| `help` | String | 否 | 控件下方说明，≤ 120 字符 |
| `constraints` | Object | 否 | 校验约束，见 §5.3 |
| `advanced` | Boolean | 否 | 默认 `false`；`true` 时收进「高级」折叠区，避免首屏过长 |

**没有 `secret` 类型**：配置一律明文，界面明文回显（02 §9 D10）。API Key 就是 `string`，`help` 里注明「明文保存在本机配置文件」即可。

### 5.2 类型枚举

| `type` | 存储形态 | 界面控件 | 说明 |
| --- | --- | --- | --- |
| `string` | String | 单行输入框 | 通用 |
| `text` | String | 多行输入框 | 长文本，如自定义提示词 |
| `int` | Int | 数字输入框 | 配合 `min` / `max` |
| `bool` | Boolean | 开关 | — |
| `enum` | String | 下拉框 | 必须在 `constraints.options` 给出选项 |
| `path` | String | 输入框 + 「浏览」按钮 | 目录或文件路径；首版只做文本编辑 + 浏览，不做写权限探测 |
| `list` | String[] | 单行输入框，逗号分隔 | 用于热词、语言多选等小集合；不做复杂列表编辑器 |

新增类型只能通过**扩展本表**实现，不允许在主程序里对某个 `providerId` 打特例（02 §11 风险登记）。

### 5.3 `constraints`

| 键 | 适用类型 | 语义 |
| --- | --- | --- |
| `pattern` | `string` / `text` / `path` | 正则（.NET 语法），保存时整体匹配 |
| `minLength` / `maxLength` | `string` / `text` / `path` / `list` | 长度约束（`list` 指条目数） |
| `min` / `max` | `int` | 数值区间，闭区间 |
| `options` | `enum` | `[{ "value": "zh", "label": "中文" }]`，`value` 唯一 |
| `itemPattern` | `list` | 每个条目须匹配 |

校验在**主程序侧本地执行**，不启动子进程。约束表达不了的语义正确性（地址能否连通、密钥是否有效）必须通过 §6 的命令验证。

### 5.4 渲染顺序

1. 按 `advanced` 分组：`false` 在前，`true` 收进「高级」折叠区。
2. 组内按 `group` 首次出现顺序排列分组。
3. 组内按 `order` 升序，`order` 相同则按声明顺序。
4. `required` 为 `true` 的字段在没有默认值时置顶（`order` 相同时）。

### 5.5 `choices`（候选值由命令提供）

有些字段的合法取值只有服务端知道（可用模型 ID、可用语音、可用区域）。这类值**不写死在 manifest 里**：manifest 只声明"去问哪个命令"，主程序负责跑命令、把结果灌进下拉。

```json
{
  "key": "model",
  "label": "模型 ID",
  "type": "string",
  "constraints": { "pattern": "^[a-z0-9][a-z0-9.\\-]{1,63}$", "maxLength": 64 },
  "choices": { "command": "models", "label": "拉取可用模型" }
}
```

| 字段 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- |
| `command` | String | 是 | 提供候选值的命令名，必须同时出现在 `commands[]` 中（规则 9） |
| `label` | String | 否 | 拉取按钮的悬停说明，≤ 24 字符；缺省时界面用内置文案 |

规则：

1. 只能用在 `string` 或 `enum` 上，其它类型声明 `choices` 属声明错误。
2. 不得与 `constraints.options` 同时出现：两者都是"候选值来源"，同时写会ambiguity。
3. 命令输出从 `data.choices` 读（§6.3），每项 `{ "value", "label" }`；主程序只认这一种形态。
4. 下拉**同时保留手填**：候选值拉到之后仍按 `constraints` 本地校验，所以 `constraints` 不能省。
5. 拉取失败不改变当前值、不阻断保存：错误写状态行，用户可继续手填。

## 6. `commands`（命令声明与 CLI 契约）

### 6.1 声明

```json
"commands": [
  {
    "name": "test",
    "label": "测试连接",
    "description": "用当前配置发起一次真实探测，不加载模型",
    "timeoutMs": 10000,
    "progress": "none",
    "showOutput": true,
    "args": []
  },
  {
    "name": "pull",
    "label": "拉取模型",
    "description": "下载当前配置指定的模型文件",
    "timeoutMs": 600000,
    "progress": "stderr",
    "showOutput": true,
    "args": [
      { "key": "modelId", "label": "模型", "type": "string", "required": false, "default": "" }
    ]
  },
  {
    "name": "info",
    "label": "显示环境信息",
    "timeoutMs": 5000,
    "progress": "none",
    "showOutput": false,
    "args": []
  }
]
```

| 字段 | 类型 | 必填 | 默认 | 说明 |
| --- | --- | --- | --- | --- |
| `name` | String | 是 | — | 子命令名，`^[a-z][a-z0-9-]{0,31}$`；同一 manifest 内唯一；保留名 `serve` 不可用 |
| `label` | String | 是 | — | 按钮文字，≤ 16 字符 |
| `description` | String | 否 | — | 悬停说明，≤ 120 字符 |
| `icon` | String | 否 | — | 图标名，取值见下；缺省渲染文字按钮，写了未知值属声明错误（规则 11） |
| `timeoutMs` | Int | 是 | — | 超时上限，`1000..1800000`（30 分钟）；超时由主进程 `Kill(entireProcessTree: true)` |
| `progress` | String | 否 | `none` | `none` / `stderr`；`stderr` 时主程序解析进度行并渲染进度条 |
| `showOutput` | Boolean | 否 | `true` | 完成后是否把 `message` 与 `data` 展示给用户 |
| `args` | Object[] | 否 | `[]` | 入参声明，字段属性同 §5.1 的 `key`/`label`/`type`/`required`/`default`/`constraints`，但**不渲染到设置页表单**，只在命令执行前弹窗收集 |

`icon` 允许取值（固定白名单，界面渲染为 36×36 图标按钮 + 悬停说明）：

| 值 | 图形 | 典型用途 |
| --- | --- | --- |
| `wifi` | 无线信号 | 测试连接 |
| `refresh` | 循环箭头 | 拉取模型 / 刷新列表 |
| `play` | 播放三角 | 试听 |
| `download` | 向下箭头 | 下载模型 |
| `info` | 圆圈 i | 显示环境信息 |
| `trash` | 垃圾桶 | 清除缓存 |

白名单外的值在注册时判为「命令声明无效」，不做静默降级 —— 降级会让 manifest 写错却看不出来。

### 6.2 调用形式

```text
<entry> <command> --config <绝对路径> [--<argKey> <值>] ...
```

- 参数名与 `args[].key` 一一对应，采用 `--key value` 形式，不做位置参数。
- `--config` 恒定附加，位于所有子命令之后、业务参数之前。
- 字符串值不需要引号转义以外的处理；主程序使用参数数组启动进程，不做 shell 拼接。
- 命令执行前，主程序先把设置页当前草稿**保存并落盘**，确保子进程读到的是最新配置。

### 6.3 stdout 契约

**只允许单行 UTF-8 JSON**，无 BOM，无前导日志：

```json
{"ok":true,"message":"连接成功，握手耗时 128 ms","data":{"latencyMs":128,"endpoint":"wss://asr.example.com/v1/stream"}}
```

| 字段 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- |
| `ok` | Boolean | 是 | 结果成败；须与退出码一致（`0` ⇔ `true`） |
| `message` | String | 是 | 面向用户的一句话，≤ 200 字符；**不得包含配置值** |
| `data` | Object | 否 | 结构化附加信息，主程序按「键: 值」列表展示，不解析语义；`choices` 键除外（见下） |

硬性要求：

1. 不得输出多行、不得输出帧、不得输出日志（日志走 stderr）。
2. stdout 总量上限 **64 KiB**；超限视为失败，主程序截断展示并记诊断。
3. 非 JSON 或缺少 `ok`：判定「输出不合规」，把原始内容脱敏后原样展示，同时给出通用失败提示。
4. `data` 中**不得出现配置值**（尤其是 API Key 原文）。

**`data.choices` 约定的候选值协议**（与 §5.5 配套）：当字段声明了 `choices.command`，主程序从该命令输出的 `data.choices` 读候选值：

```json
{"ok":true,"message":"已取回 3 个可用模型","data":{"choices":[
  {"value":"moss-live-1.0","label":"moss-live-1.0"},
  {"value":"moss-live-1.0-2026-11-02","label":"moss-live-1.0-2026-11-02"}
]}}
```

| 规则 | 说明 |
| --- | --- |
| 形态 | 数组，每项 `{ "value", "label" }`；`label` 缺省时用 `value` |
| 过滤 | 空 `value` 与重复 `value` 直接跳过，不做失败判定 |
| 展示 | 该键**不进**「键: 值」结果列表，只用于填下拉 |
| 失败 | 数组形态不符时返回空集，命令本身仍算成功；空集时界面提示「未取回任何候选值」 |
| 限制 | 候选值总量上限 512 项（受 64 KiB stdout 上限约束） |
### 6.4 stderr 与进度

- stderr 自由输出诊断，主程序**按行**收集，单次进程上限 1 MiB，超出丢弃并记一条「stderr 溢出」。
- `progress = stderr` 时，进度行格式固定：

```text
progress: 42 正在下载 320/768 MB
```

`progress:` 前缀 + 空格 + `0..100` 整数 + 空格 + 可读描述。不匹配该格式的行按普通诊断处理。

### 6.5 退出码

| 退出码 | 含义 | 主程序展示 |
| --- | --- | --- |
| `0` | 成功 | 成功提示（`showOutput` 为 `true` 时展示 `message` / `data`） |
| `1` | 校验失败（配置不可用） | 失败提示，红色 |
| `2` | 参数错误（缺必填、类型不符） | 失败提示，指出具体参数 |
| `3` | 环境缺失（模型未下载、依赖未安装） | 失败提示，附 `message` 中的补装指引 |
| `4` | 网络失败（DNS、超时、连接被拒） | 失败提示，可重试 |
| 其他 | 未知 | 通用失败提示，附退出码 |
| 被 Kill | 超时或用户取消 | 「已取消」或「超时」 |

`ok` 与退出码冲突时**以退出码为准**，并记诊断。

### 6.6 并发与生命周期

| 规则 | 说明 |
| --- | --- |
| 同一 provider 同时只允许一个 CLI 实例 | 运行中禁用该 provider 的全部命令按钮 |
| 运行中改配置 | 禁用保存；用户须等命令结束 |
| 运行中切换供应商 | 禁用 |
| 主进程退出 | 终止所有在运行的 CLI 进程树 |
| CLI 进程与 serve 进程 | 可同时存在；CLI 不得与 serve 争抢同一可写资源（模型下载目录须自行加锁） |
| 命令执行不得要求 serve 停止 | 测试连接与运行中服务互不影响 |

## 7. 配置存储

### 7.1 文件结构

`providers/<id>/config.json`：

```json
{
  "endpoint": "wss://asr.example.com/v1/stream",
  "apiKey": "sk-abc123",
  "language": "zh",
  "hotwords": ["Sayinput", "白三明"],
  "vadSensitivity": 0.5
}
```

| 规则 | 说明 |
| --- | --- |
| 结构 | **扁平 map**：键为 `fields[].key`，值为对应类型 |
| 包装 | 不加 `{ "values": {...} }` 之类包装层 |
| 未知键 | 原样保留，不删除、不改写 |
| 缺键 | 运行时按 manifest `default` 处理，**不写回文件** |
| 编码 | UTF-8 无 BOM，小驼峰对齐 manifest 的 `key` |
| 明文 | 不加密、不存系统凭据（02 §9 D10） |
| 缩进 | 2 空格，便于人工编辑 |

### 7.2 写入

- 必须先写 `<config.json>.tmp` 再原子替换，禁止原地截断重写（Kill 可能随时发生，03 §9 硬性约定 10）。
- 首次使用某 provider 时若文件不存在，主程序以 manifest 默认值生成一份并落盘。
- 手动编辑导致的 JSON 损坏：主程序备份为 `config.bad.json`，以默认值重建，并在设置页提示「配置已重置，原文件已备份」。与 07 §1.2 的 `config.bad.json` 同名规则一致。

### 7.3 活动供应商

活动供应商记在主程序 `config.json` 的 `provider` 对象：

| 键 | 类型 | 默认 | 说明 |
| --- | --- | --- | --- |
| `provider.active.asr` | String | `""` | 指向 `speechs/<id>` 的 `id`；空串表示回落到进程内推理 |

`provider.active.asr` 指向的 provider 不存在或不可用：主程序回落到进程内推理，并在设置页提示「所选供应商不可用」。不清空用户的选择，以便其修复后自动恢复。

## 8. 校验规则汇总

主程序在注册 provider 时逐条校验，任一条失败即标记不可用并给出**可读原因**：
| 9 | `fields[].key` 在 manifest 内唯一，`type` 在 §5.2 枚举内，`choices` 只能用在 `string`/`enum` 上且不与 `options` 并存、指向的命令必须已声明 | 「字段声明无效：`<key>`」 |
| # | 规则 | 失败原因文案 |
| 11 | `commands[].name` 唯一、不以 `serve` 命名、`timeoutMs` 在区间内、`icon` 缺省或在白名单内 | 「命令声明无效：`<name>`」 |
| 1 | `manifest.json` 存在且可解析为严格 JSON（UTF-8 无 BOM，无注释、无尾随逗号） | 「manifest.json 格式错误」 |
| 2 | `manifestVersion` ≤ 主程序支持的最高版本 | 「manifest 版本过高，请升级主程序」 |
| 3 | `id` 匹配 `^[a-z0-9][a-z0-9-]{1,48}$` 且等于目录名 | 「id 与目录名不一致」 |
| 4 | `id` 在全库唯一 | 「id 与其他供应商重复」 |
| 5 | `runtimes` 至少一条，`rid` 在允许集合内且不重复 | 「runtimes 无效」 |
| 6 | 每条 `entry` 首段等于本条 `rid`，规范化后仍在 `speechs/<id>/<rid>/` 内（拒绝 `..`、绝对路径、符号链接逃逸） | 「入口路径越界」 |
| 7 | `slot` 为已知槽位 | 静默忽略（不展示） |
| 8 | `capabilities` 必填字段齐备，`partial` 取值合法 | 「capabilities 声明不完整」 |
| 9 | `fields[].key` 在 manifest 内唯一，`type` 在 §5.2 枚举内 | 「字段声明无效：`<key>`」 |
| 10 | `fields[].constraints` 与 `type` 匹配（如 `enum` 必须有 `options`） | 「字段约束无效：`<key>`」 |
| 11 | `commands[].name` 唯一、不以 `serve` 命名、`timeoutMs` 在区间内 | 「命令声明无效：`<name>`」 |
| 12 | 当前 RID 在 `runtimes` 中 | 「不支持当前系统」 |
| 13 | 当前 RID 的入口文件存在 | 「缺少可执行文件」 |
| 14 | 入口文件为原生可执行体（不含托管运行时/程序集） | 「入口不是 Native AOT 产物」 |
| 15 | 发布产物：`runtimes` 只含当前 RID，其他 RID 子目录已剔除 | 发布脚本校验，不在运行期 |

校验分三层，规则本身只存在一份（`ManifestValidator`），运行期、测试、发布脚本共用：

| 层 | 执行者 | 覆盖规则 | 拦住什么 |
| --- | --- | --- | --- |
| 运行期 | `ProviderRegistry` | 1–13 | 用户手改 manifest、第三方塞包 |
| 测试 | `ManifestValidatorTests` | 1–13 + 入库文件与子进程源码一致性 | manifest 与代码漂移 |
| 发布 | `scripts/release.ps1` | 13–15 + 当前 RID 子目录存在 | 包漏文件、包多文件 |

一致性校验（测试层）针对仓库内真实 `speechs/*/`：`id` 等于目录名、`version` 等于子进程 csproj 的 `Version`、`commands[].name` 在子进程源码里有对应分支、`capabilities.partial` 等于子进程源码里的常量。**测试只比对不写回**：manifest 保持人工手写并且可以 review，生成器会让契约从 diff 里消失。

校验失败**不静默丢弃**：provider 以「不可用」状态出现在设置页，附原因与目录路径，方便用户排查（02 §5 强制规则 3）。

## 9. 发布、打包与构建期校验

### 9.1 入库与产物

| 位置 | 内容 |
| --- | --- |
| 仓库 `speechs/<id>/` | `manifest.json`（全 RID）+ `win-x64/`、`osx-*`、`linux-*` 各子目录 |
| 发布产物 `speechs/<id>/` | `manifest.json`（已裁剪）+ **仅当前 RID** 一个子目录 |

子进程一律为 Self-Contained + Native AOT 单文件（02 §9 D8），由 `scripts/release.ps1` 在主程序发布后逐 RID 追加一次子进程发布。交叉编译沿用主程序同一条 `PublishAotCross.Tools` 链路（`-p:UsePublishAotCross=true`），不新建工具链。

### 9.2 逐 RID 打包流程

```mermaid
flowchart TD
    A["读取 speechs/*/manifest.json"] --> B["运行期规则 1–13 全量校验"]
    B -->|失败| X["Fail：停发布，报 provider 与规则号"]
    B -->|通过| C["逐 provider × 逐 RID"]
    C --> D["dotnet publish 子进程 AOT"]
    D --> E["产物写入 speechs/id/rid/"]
    E --> F{"当前 RID?"}
    F -->|否| G["丢弃该 RID 子目录"]
    F -->|是| H["保留子目录"]
    H --> I["裁剪 manifest.runtimes 至当前 RID"]
    I --> J["写回产物 manifest（原文件不变）"]
    J --> K["校验规则 14–15"]
    K --> L{"AOT 标记扫描"}
    L -->|发现 .dll/hostfxr| M["Fail"]
    L -->|通过| N["打包"]
```

- 裁剪只在**产物副本**上做，仓库内 `manifest.json` 不被改写，保证可复现且可 review。
- 裁剪后保留 `manifestVersion`、`id`、`version` 等全部其他字段原值，只改 `runtimes` 数组。
- 产物里 `runtimes` 恰好一条，因此运行期规则 12 在正式包里恒真；它对用户手动拼包、开发期直接跑 `speechs/` 才有实际意义。

### 9.3 为什么不能在构建期跑子进程生成 manifest

`release.ps1` 用 `PublishAotCross` 产非宿主 RID 的二进制，这些文件**在构建机上可以产出但无法执行**。因此以下三条路径全部不可行：

- 子进程启动时写自己的 manifest（交叉产物根本跑不起来）；
- 发布后跑 `provider --describe > manifest.json`（同上，仅宿主 RID 能跑）；
- 构建期用 AOT 单文件自省能力生成（跨架构同样跑不起来）。

所以 manifest 是**人工手写 + 构建期机器校验**（02 §9 D9）。这不降低可靠性：漂移由 §8 的一致性测试拦住，而且契约文件保留在 diff 里。

### 9.4 发布脚本必须断言的项

| # | 断言 | 失败后果 |
| --- | --- | --- |
| 1 | 每个 provider 的产物 `manifest.json` 存在且为 UTF-8 无 BOM | 主程序加载失败 |
| 2 | 产物 `runtimes` 长度 == 1 且等于当前 RID | 包内包含多余平台产物，体积虚高 |
| 3 | `speechs/<id>/` 下只有当前 RID 一个子目录 | 同上 |
| 4 | `entry` 指向的文件存在且非空 | 「缺少可执行文件」 |
| 5 | `speechs/` 下不存在 `*.dll`、`*.deps.json`、`*.runtimeconfig.json`、`hostfxr*` | 不是 AOT 产物 |
| 6 | 宿主 RID 包：跑 `speechs/<id>/<rid>/<段名>(.exe) --help` 返回退出码 ≤ 2（仅冒烟，不解析 manifest） | 入口不可执行 |

第 6 条只对宿主 RID 执行，因为其他 RID 的二进制在本机跑不了。可执行体名由 `id` 推导（§3.2.1），脚本不得写死为 `provider`。

## 10. 完整示例

```json
{
  "manifestVersion": 1,
  "id": "qwen3-cloud-asr",
  "name": "Qwen3 云端识别",
  "description": "通过 WebSocket 流式识别，支持热词偏置",
  "version": "1.2.0",
  "slot": "asr",
  "runtimes": [
    { "rid": "win-x64", "entry": "win-x64/Qwen3CloudAsr.exe" },
    { "rid": "osx-arm64", "entry": "osx-arm64/Qwen3CloudAsr" },
    { "rid": "linux-x64", "entry": "linux-x64/Qwen3CloudAsr" }
  ],
  "capabilities": {
    "partial": "delta",
    "streaming": true,
    "audio": { "sampleRate": 16000, "channels": 1, "chunkMs": 40 },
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
      "default": "",
      "placeholder": "wss://asr.example.com/v1/stream",
      "help": "完整的 WebSocket 地址",
      "constraints": { "pattern": "^wss?://.+", "maxLength": 512 }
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
      "help": "明文保存在本机配置文件"
    },
    {
      "key": "language",
      "label": "识别语言",
      "type": "enum",
      "group": "识别",
      "order": 10,
      "default": "zh",
      "constraints": {
        "options": [
          { "value": "zh", "label": "中文" },
          { "value": "en", "label": "英文" },
          { "value": "auto", "label": "自动" }
        ]
      }
    },
    {
      "key": "hotwords",
      "label": "热词",
      "type": "list",
      "group": "识别",
      "order": 20,
      "default": [],
      "help": "逗号分隔，最多 200 条",
      "constraints": { "maxLength": 200, "itemPattern": "^.{1,32}$" }
    },
    {
      "key": "vadSensitivity",
      "label": "VAD 灵敏度",
      "type": "int",
      "group": "高级",
      "order": 10,
      "advanced": true,
      "default": 50,
      "help": "0–100，越高越容易触发出声判定",
      "constraints": { "min": 0, "max": 100 }
    },
    {
      "key": "strictMode",
      "label": "严格模式",
      "type": "bool",
      "group": "高级",
      "order": 20,
      "advanced": true,
      "default": false
    }
  ],
  "commands": [
    {
      "name": "test",
      "label": "测试连接",
      "description": "用当前配置发起一次真实探测，不加载模型",
      "timeoutMs": 10000,
      "progress": "none",
      "showOutput": true,
      "args": []
    },
    {
      "name": "pull",
      "label": "拉取资源",
      "description": "下载运行所需资源",
      "timeoutMs": 600000,
      "progress": "stderr",
      "showOutput": true,
      "args": []
    }
  ]
}
```

对应 `config.json`：

```json
{
  "endpoint": "wss://asr.example.com/v1/stream",
  "apiKey": "sk-abc123",
  "language": "zh",
  "hotwords": ["Sayinput", "白三明"],
  "vadSensitivity": 50,
  "strictMode": false
}
```

## 11. 与其他文档的关系

| 文档 | 关系 |
| --- | --- |
| [02-语音桥接子进程规划](./02-语音桥接子进程规划.md) | 上游规划；本文是其 §5 供应商发现、§6 配置模型、§7 双模式的落地契约 |
| [03-stdio桥接契约](./03-stdio桥接契约.md) | serve 模式的帧契约；本文的 `capabilities.partial` 决定其 `Partial` 语义 |
| [04-线上整理方案](./04-线上整理方案.md) | 同类「引擎可切换」思路在整理上的实现，使用主程序内配置而非 manifest，两者互不依赖 |
| `docs/项目总纲/策划/07-数据与配置规范.md` | `providers/` 目录需补入 §1.2；`provider.active.asr` 需补入 config schema |
| `docs/项目总纲/策划/04-模块详细设计.md` | `ProviderDescriptor` 等模型定稿后需回写 |
