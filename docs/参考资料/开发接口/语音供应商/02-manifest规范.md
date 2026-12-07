# manifest 规范

文件名固定 `manifest.json`，UTF-8 无 BOM，**严格 JSON**：不允许注释、不允许尾随逗号、不允许命名浮点字面量。

manifest 由人**手写并入库**，不由子进程生成。原因：交叉编译产物在构建机上无法执行，任何「启动时自述」的方案都会让出包的 RID 丢失描述。

## 1. 顶层字段

| 字段 | 类型 | 必填 | 约束 | 说明 |
| --- | --- | --- | --- | --- |
| `manifestVersion` | Int | 是 | ≤ `1` | 结构版本；大于 `1` 报「manifest 版本过高，请升级主程序」 |
| `id` | String | 是 | `^[a-z0-9][a-z0-9-]{1,48}$`，等于目录名 | 供应商唯一标识 |
| `name` | String | 是 | 1–32 字符 | 展示名 |
| `description` | String | 否 | ≤ 120 字符 | 设置页卡片副标题 |
| `version` | String | 是 | 非空，等于工程 `Version` | 供应商自身版本 |
| `slot` | String | 是 | 目前只有 `asr` | 能力槽位；未知取值不报错，但该 provider 无法被选为 `asr` |
| `runtimes` | Object[] | 是 | 至少 1 条 | 平台与入口清单，见 §2 |
| `capabilities` | Object | 是 | — | 能力声明，见 §3 |
| `fields` | Object[] | 是 | 可为 `[]` | 配置字段声明，见 §4 |
| `commands` | Object[] | 否 | 缺省 `[]` | 命令声明，见 §5 |

未知顶层键原样保留，往返不丢。

## 2. `runtimes`

```json
"runtimes": [
  { "rid": "win-x64",   "entry": "win-x64/QianwenAsr.exe" },
  { "rid": "linux-x64", "entry": "linux-x64/QianwenAsr" }
]
```

| 字段 | 类型 | 必填 | 约束 |
| --- | --- | --- | --- |
| `rid` | String | 是 | 只能是 `win-x64`、`osx-x64`、`osx-arm64`、`linux-x64`、`linux-arm64` |
| `entry` | String | 是 | 形如 `<rid>/<段名>(.exe)`，首段逐字等于本条 `rid`，且不越出 `speechs/<id>/<rid>/` |

- 同一 `rid` 重复出现：取第一条，其余忽略。
- 当前平台不在 `runtimes` 中：provider 可见但灰显「不支持当前系统」，不可选中。
- 当前 RID 的入口文件必须存在且为原生单文件，否则报「缺少可执行文件」或「入口不是 Native AOT 产物」。
- 入库文件保留全部 RID；发布产物只保留当前 RID 一条（裁剪只发生在产物副本上）。
- 非当前 RID 的条目不做存在性与文件头检查。

## 3. `capabilities`

```json
"capabilities": {
  "partial": "snapshot",
  "streaming": true,
  "audio": { "sampleRate": 16000, "channels": 1, "chunkMs": 40 },
  "languages": ["zh", "en"]
}
```

| 字段 | 类型 | 必填 | 默认 | 约束 |
| --- | --- | --- | --- | --- |
| `partial` | String | 否则降为 `none` | `none` | 实际只支持 `snapshot`（见 README §5 第 1 条）；未知取值静默降为 `none` |
| `streaming` | Boolean | 否 | `true` | 是否支持边录边出文本；`false` 时主进程不开流式会话，设置页也隐藏实时开关 |
| `audio.sampleRate` | Int | 否 | `16000` | 声明了必须为正；未声明不报错。主进程恒上送 16 kHz |
| `audio.channels` | Int | 否 | `1` | 声明了必须为正；未声明不报错 |
| `audio.chunkMs` | Int | 否 | `40` | 声明了必须为正；未声明不报错 |
| `languages` | String[] | 否 | `["zh"]` | **仅作声明，主进程当前不读它** |

⚠️ **省略整个 `capabilities` 不会报错**。解析层替它补上 `new ProviderCapabilities()`，校验器永远看不到 null，规则 8 实际是空转。后果是静默变成 `partial=none` + `streaming=true`：能边录边识别，但**没有中途草稿**，且没有任何提示。

`capabilities` 里**真正被读取的只有两个**：

| 字段 | 消费点 | 实际效果 |
| --- | --- | --- |
| `streaming` | `ProviderAsrEngine.CanStream`、`SettingsViewModel.ShowStreamingPreviewSwitch` | `false` 时不会开流式会话，且设置页隐藏整个「实时」开关区 |
| `partial` | `ProviderAsrEngine.ResolvePreview`、`ShowStreamingPreviewDraftSwitch` | `none` 时不推草稿；设置页只隐藏「实时预览草稿」这一项，保留「实时转写」 |

其余字段（`audio` 三项、`languages`）**既不改变行为，也不会触发任何校验失败**（缺失时同样被默认值补齐），设置页也不会据它们提示用户。

`partial=snapshot` + `streaming=true` 是唯一能同时拿到**实时转写**与**实时草稿**的组合。`streaming=true` + `partial=none` 可以边录边识别（终稿更早），但中途没有草稿可上屏。

`capabilities.audio` **不改变主进程行为，也不产生任何界面提示**：主程序恒定上送 `16000 / 1 / pcm_s16le / 40ms`。`MatchesMainProcess` 属性存在但**没有消费点**，所以声明与实际不符时用户不会看到任何警告。转换必须由子进程自己完成，不要指望界面提醒用户。

`capabilities.languages` 同样**不改变界面行为**：设置页的语言候选只来自供应商自己声明的 `fields[]`。想让用户能选语言，就在 `fields[]` 里声明一个 `enum` 或带 `choices` 的字段。

注意两个语言来源**互不相干**，必须想清楚用哪个：

| 来源 | 内容 | 由谁消费 |
| --- | --- | --- |
| `SessionStart.language` | 主程序全局设置映射后的值（`zh` / `en` / `auto`） | 主进程下发，子进程可选消费 |
| `fields[]` 的语言字段 | 本供应商的独立设置 | 子进程读 `config.json` |

现成的两个 provider 都**只读自己的 `config.json`**，不消费 `SessionStart.language`。如果你的实现要跟随主程序设置，请优先用 `SessionStart.language`，并在语言字段的 `help` 里写明「此处仅在本供应商自己判断语种时生效」。

`partial` 语义：

| 值 | `Partial.text` 语义 | 主进程渲染 |
| --- | --- | --- |
| `snapshot` | 该段到目前的**完整文本** | 整条覆盖该段草稿 |
| `none` | 不发 `Partial` | 只等 `Final` |
| `delta` | （设计值，当前**不可用**） | 会按覆盖处理，导致文本碎片化 |

## 4. `fields`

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
    "constraints": { "pattern": "^wss?://.+", "maxLength": 512 }
  }
]
```

### 4.1 字段属性

| 字段 | 类型 | 必填 | 默认 | 约束 |
| --- | --- | --- | --- | --- |
| `key` | String | 是 | — | `^[a-zA-Z][a-zA-Z0-9]{0,49}$`，同一 manifest 内唯一 |
| `label` | String | 是 | — | ≤ 24 字符 |
| `type` | String | 是 | — | 见 §4.2 |
| `group` | String | 否 | 「通用」 | 分组标题，同组渲染在一起 |
| `order` | Int | 否 | 声明顺序 | 组内升序 |
| `required` | Boolean | 否 | `false` | 保存时强制非空 |
| `default` | 任意 | 否 | 见 §4.3 | 类型须与 `type` 匹配 |
| `placeholder` | String | 否 | — | 输入框水印 |
| `help` | String | 否 | — | ≤ 120 字符 |
| `advanced` | Boolean | 否 | `false` | `true` 收进「高级」折叠区 |
| `constraints` | Object | 否 | — | 见 §4.4 |
| `choices` | Object | 否 | — | 候选值由命令提供，见 §4.5 |

### 4.2 类型

| `type` | 存储形态 | 控件 | 可用的约束键 |
| --- | --- | --- | --- |
| `string` | String | 单行输入 | `pattern`、`minLength`、`maxLength` |
| `text` | String | 多行输入 | `pattern`、`minLength`、`maxLength` |
| `int` | Int | 数字输入 | `min`、`max` |
| `bool` | Boolean | 开关 | — |
| `enum` | String | 下拉 | `options`（必须有，除非改由 `choices` 提供） |
| `path` | String | 单行输入 | `pattern`、`minLength`、`maxLength` |
| `list` | String[] | 逗号分隔单行 | `minLength`、`maxLength`（条目数）、`itemPattern` |

没有 `secret` 类型。API Key 就是 `string`，界面明文回显，`help` 里注明「明文保存在本机配置文件」即可。

### 4.3 缺省 `default`

| `type` | 缺省值 |
| --- | --- |
| `string` / `text` / `path` | `""` |
| `int` | `0` |
| `bool` | `false` |
| `enum` | 首个选项的 `value` |
| `list` | `[]` |

缺键在运行期按 `default` 处理，**不写回文件**。

### 4.4 `constraints`

| 键 | 适用类型 | 语义 |
| --- | --- | --- |
| `pattern` | `string` / `text` / `path` | .NET 正则，保存时整体匹配 |
| `minLength` / `maxLength` | `string` / `text` / `path` / `list` | 长度；`list` 指条目数 |
| `min` / `max` | `int` | 闭区间；`min > max` 属声明错误 |
| `options` | `enum` | `[{ "value": "zh", "label": "中文" }]`，`value` 非空且唯一 |
| `itemPattern` | `list` | 每个条目须匹配 |

约束表达不了的语义正确性（地址能否连通、密钥是否有效）必须交给 §5 的命令验证。

保存时的判定细节（直接影响用户看到什么）：

| 项 | 行为 |
| --- | --- |
| `required` | `bool` 不参与非空判定；`int` 恒视为非空 |
| `pattern` | 文本框为空时**跳过**校验（空值交给 `required` 判） |
| `list` 分隔 | 同时接受英文逗号与中文逗号，条目首尾空白被去掉 |
| `enum` 值不在选项内 | 回退到首个选项，不报错 |
| 正则超时 | 200 ms；超时按不匹配处理 |

### 4.5 `choices`

有些合法取值只有服务端知道（模型 ID、可用语音、可用区域）。这类值不写死在 manifest 里，只声明「去问哪个命令」。

```json
{
  "key": "model",
  "label": "模型 ID",
  "type": "string",
  "constraints": { "pattern": "^[a-z0-9][a-z0-9.\\-]{1,63}$", "maxLength": 64 },
  "choices": { "command": "models", "label": "拉取可用模型" }
}
```

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `command` | 是 | 命令名，必须同时出现在 `commands[]` 中 |
| `label` | 否 | 拉取按钮悬停说明 |

规则：

1. 只能用在 `string` 或 `enum` 上。
2. 不得与 `constraints.options` 同时出现。
3. 候选值从该命令输出的 `data.choices` 读取（见 04 §3）。
4. 下拉**保留手填**，因此 `constraints` 不能省。
5. 拉取失败不改变当前值、不阻断保存。

### 4.6 渲染顺序

1. `advanced=false` 在前，`true` 收进「高级」折叠区。
2. 分组按 `group` 首次出现顺序排列。
3. 组内按 `order` 升序；`order` 相同按声明顺序。
4. `required=true` 且无 `default` 的字段在同序时置顶。

## 5. `commands`

```json
"commands": [
  {
    "name": "ping",
    "label": "测试连接",
    "icon": "wifi",
    "description": "用当前配置真实建连一次",
    "timeoutMs": 20000,
    "progress": "none",
    "showOutput": true,
    "args": []
  }
]
```

| 字段 | 类型 | 必填 | 默认 | 约束 |
| --- | --- | --- | --- | --- |
| `name` | String | 是 | — | `^[a-z][a-z0-9-]{0,31}$`，同一 manifest 内唯一，不得为 `serve` |
| `label` | String | 是 | — | ≤ 16 字符 |
| `icon` | String | 否 | — | 白名单取值，见下；写了未知值属声明错误 |
| `description` | String | 否 | — | ≤ 120 字符 |
| `timeoutMs` | Int | 是 | — | `1000..1800000`；超时由主进程 `Kill(entireProcessTree: true)` |
| `progress` | String | 否 | `none` | `none` 或 `stderr` |
| `showOutput` | Boolean | 否 | `true` | 完成后是否展示 `message` 与 `data`。**主进程当前不读**：结果总是展示 |
| `args` | Object[] | 否 | `[]` | 入参声明。**当前不生效**（见下方说明） |

`args[]` 属性同 §4.1 的 `key` / `label` / `type` / `required` / `default` / `constraints`。

> **当前不生效**：桌面端执行命令时固定传空参数集，`args[]` 声明不产生任何 `--<key> <value>`。需要入参的 provider 应拆成多个命令，或从 `config.json` 读固定值。

`icon` 白名单：

| 值 | 用途 |
| --- | --- |
| `wifi` | 测试连接 |
| `refresh` | 拉取 / 刷新 |
| `play` | 试听 |
| `download` | 下载 |
| `info` | 环境信息 |
| `trash` | 清除缓存 |

缺省不画图标，只用文字按钮。

## 6. 校验规则

运行期在注册 provider 时逐条执行。**任一条失败即标记不可用**，设置页显示原因与目录路径，不静默丢弃。

| # | 规则 | 失败文案 |
| --- | --- | --- |
| 1 | 存在且为严格 JSON（UTF-8 无 BOM，无注释、无尾随逗号） | manifest.json 格式错误 |
| 2 | `manifestVersion` ≤ 1 | manifest 版本过高，请升级主程序 |
| 3 | `id` 合规且等于目录名；`name`、`version` 非空；`name` ≤ 32、`description` ≤ 120 | id 与目录名不一致 |
| 4 | `id` 在全库唯一 | id 与其他供应商重复 |
| 5 | `runtimes` 非空；`rid` 在允许集合内 | runtimes 无效 |
| 6 | `entry` 首段等于 `rid`，不越界，不逃逸符号链接 | 入口路径越界 |
| 7 | `slot` 为已知槽位 | 不报错；条目仍在列表可见，但无法被选为 `asr` |
| 8 | `capabilities`——**实际不生效**：解析层总是补齐默认对象，本规则永远通过 | capabilities 声明不完整（不会触发） |
| 9 | `fields[].key` 合规且唯一；`type` 在枚举内；`label` 非空且 ≤ 24；`help` ≤ 120；`choices` 合法 | 字段声明无效：`<key>` |
| 10 | `constraints` 与 `type` 匹配；`enum` 有候选值；`value` 非空且唯一；`min ≤ max`；`default` 与 `type` 匹配 | 字段约束无效：`<key>` |
| 11 | `commands[].name` 合规、唯一、非 `serve`；`label` ≤ 16；`timeoutMs` 在区间内；`progress` 合法；`icon` 在白名单内或空；`args` 无空 `key` | 命令声明无效：`<name>` |
| 12 | 当前 RID 在 `runtimes` 中 | 不支持当前系统 |
| 13 | 当前 RID 的 `entry` 文件存在 | 缺少可执行文件 |
| 14 | `entry` 为原生单文件（无托管运行时伴随文件） | 入口不是 Native AOT 产物 |
| 15 | 发布产物 `runtimes` 恰含当前 RID，且无其他 RID 子目录 | 产物包含其他 RID 或越界文件 |

规则 15 只在发布脚本中执行，不在运行期执行。

**易踩的坑**：

- **`capabilities` 缺失、`audio` 缺失、`languages` 为空都不会报错**：解析层先补齐默认值，校验器看不到空值。规则 8 实际是空转。
- `partial` 未知取值按 `none` 降级，不报错。
- `enum` 缺少 `options` 且没有 `choices` 才报错；两者都有也报错。

## 7. 完整示例

```json
{
  "manifestVersion": 1,
  "id": "example-asr",
  "name": "示例实时识别",
  "description": "按句回传转写文本，只取上行转写",
  "version": "0.1.0",
  "slot": "asr",
  "runtimes": [
    { "rid": "win-x64", "entry": "win-x64/ExampleAsr.exe" },
    { "rid": "osx-x64", "entry": "osx-x64/ExampleAsr" },
    { "rid": "osx-arm64", "entry": "osx-arm64/ExampleAsr" },
    { "rid": "linux-x64", "entry": "linux-x64/ExampleAsr" },
    { "rid": "linux-arm64", "entry": "linux-arm64/ExampleAsr" }
  ],
  "capabilities": {
    "partial": "snapshot",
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
      "default": "wss://asr.example.com/v1/stream",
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
      "help": "明文保存在本机配置文件",
      "constraints": { "minLength": 8, "maxLength": 512 }
    },
    {
      "key": "model",
      "label": "模型 ID",
      "type": "string",
      "group": "识别",
      "order": 10,
      "required": true,
      "default": "example-streaming",
      "choices": { "command": "models", "label": "取回可用模型" },
      "constraints": { "pattern": "^[a-z0-9][a-z0-9.\\-]{1,63}$", "maxLength": 64 }
    },
    {
      "key": "language",
      "label": "识别语言",
      "type": "enum",
      "group": "识别",
      "order": 20,
      "default": "auto",
      "help": "auto 表示不向服务端提示语种",
      "constraints": {
        "options": [
          { "value": "zh", "label": "中文" },
          { "value": "en", "label": "英文" },
          { "value": "auto", "label": "自动判断" }
        ]
      }
    },
    {
      "key": "hotwords",
      "label": "热词",
      "type": "list",
      "group": "识别",
      "order": 30,
      "default": [],
      "help": "逗号分隔，最多 200 条",
      "constraints": { "maxLength": 200, "itemPattern": "^.{1,32}$" }
    },
    {
      "key": "tailSilenceMs",
      "label": "收尾补静音",
      "type": "int",
      "group": "高级",
      "order": 10,
      "advanced": true,
      "default": 800,
      "help": "发出结束后补的静音毫秒数，须长于服务端判句阈值",
      "constraints": { "min": 0, "max": 3000 }
    }
  ],
  "commands": [
    {
      "name": "ping",
      "label": "测试连接",
      "icon": "wifi",
      "description": "用当前配置真实建连一次后立即收尾",
      "timeoutMs": 20000,
      "progress": "none",
      "showOutput": true,
      "args": []
    },
    {
      "name": "models",
      "label": "取回模型",
      "icon": "refresh",
      "description": "返回可用模型清单，不改动服务端状态",
      "timeoutMs": 15000,
      "progress": "none",
      "showOutput": true,
      "args": []
    }
  ]
}
```

对应 `config.json`（扁平 map，键即 `fields[].key`）：

```json
{
  "endpoint": "wss://asr.example.com/v1/stream",
  "apiKey": "",
  "model": "example-streaming",
  "language": "auto",
  "hotwords": [],
  "tailSilenceMs": 800
}
```
