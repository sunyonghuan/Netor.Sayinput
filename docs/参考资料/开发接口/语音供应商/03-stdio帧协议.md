# stdio 帧协议

主进程与 provider 子进程之间的唯一通信契约。任何一端偏离即视为缺陷。

## 1. 传输

| 项 | 值 |
| --- | --- |
| 协议版本 | `2` |
| 传输 | 匿名管道（`stdin` / `stdout`），同机父子进程 |
| 交互模型 | 两条独立单向流，**没有请求/响应对，没有 ack** |
| 二进制安全 | 是；载荷不转义、不加换行、不 base64 |
| 切帧 | 5 字节头 + 载荷，长度前缀 |
| 诊断 | `stderr` 自由文本，永不解析为帧 |
| 配置 | 命令行 `--config <路径>`，协议内不传配置值 |

方向由类型字节的高半字节表达：`0x0x` 上行（主进程 → 子进程），`0x8x` 下行（子进程 → 主进程）。收到反方向位的帧属协议错误。

### 1.1 跨语言提醒

协议只依赖「字节流 + 小端整数 + JSON」，与实现语言无关。任意语言只要满足三点即可：以**二进制模式**读写标准流（不要做 CRLF 转换）、按小端解析长度、每帧写完 flush。以下示例用 C#（与主进程共用同一份常量），换成其他语言时只改语法，不改字节布局。

## 2. 帧格式

```text
 0        1                       5                         5+length
+--------+-----------------------+-------------------------+
| type   | length (UInt32 LE)    | payload                 |
| 1 byte | 4 bytes               | length bytes            |
+--------+-----------------------+-------------------------+
```

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `type` | Byte | 帧类型，见 §3 |
| `length` | UInt32 小端 | **仅载荷**字节数，不含头部；`0` 合法 |
| `payload` | Byte[] | 长度必须**恰好**等于 `length` |

硬性规则：

1. `MaxFrameLength = 1048576`（1 MiB）。读到超限 `length` 立即判协议错误并终止，**不得尝试分配内存**。
2. 未知 `type`：跳过该帧载荷继续（前向兼容）；连续未知帧超过 100 个判协议错误。
3. 帧不可按流边界理解：一次 `read` 不等于一帧，必须循环累加到 `length` 满。
4. 每帧写完立即 flush。管道有块缓冲，攒批等于凭空增加延迟。

上行方向同样受限：单帧载荷超过 1 MiB 时主进程直接抛 `SpeechProtocolException`，该帧不会写出。实际的上行帧都是 1280 字节音频或小 JSON，只有把大块数据塞进一帧才会踩到。

## 3. 帧类型

### 3.1 上行（主进程 → 子进程 `stdin`）

| type | 名称 | 载荷 | 频率 | 可丢 |
| --- | --- | --- | --- | --- |
| `0x01` | `SessionStart` | UTF-8 JSON | 每次会话一次 | 否 |
| `0x02` | `AudioChunk` | 裸 PCM | 每 40 ms 一帧 | 是 |
| `0x03` | `SessionEnd` | 空 | 会话正常结束一次 | 否 |
| `0x04` | `Abort` | 空 | 用户取消时一次 | 否 |
| `0x05` | `Ping` | 空 | 契约保留 | 是 |

### 3.2 下行（子进程 → 主进程 `stdout`）

| type | 名称 | 载荷 | 频率 | 主进程处理 |
| --- | --- | --- | --- | --- |
| `0x80` | `ProcessState` | UTF-8 JSON | 状态变化时 | 更新状态与提示 |
| `0x81` | `Ready` | UTF-8 JSON | 每会话一次 | 标记就绪（不解析载荷） |
| `0x82` | `Partial` | UTF-8 JSON | 上游每增量一次 | 覆盖该段草稿 |
| `0x83` | `Final` | UTF-8 JSON | 每段一次 | 累积终稿 |
| `0x84` | `Failed` | UTF-8 JSON | 出错时 | 记录并展示原因 |
| `0x85` | `Closed` | UTF-8 JSON | 每会话一次，终帧 | 结束本会话 |
| `0x86` | `Pong` | 空 | 回应 `Ping` | 静默丢弃 |

所有 JSON 载荷为 **UTF-8 无 BOM**，键名小驼峰。**未知字段必须忽略，缺失可选字段按默认值处理**（这条同时保证前后兼容）。

## 4. 载荷定义

### 4.1 `ProcessState`（0x80）

```json
{ "state": "warming", "progress": 42, "message": "加载声学模型" }
```

| `state` | 含义 | 主进程行为 |
| --- | --- | --- |
| `warming` | 初始化中（建连、加载模型） | 只更新状态与 `message`。启动后一直停在 `warming` 会在 30 s 后判启动失败；会话中状态非 `ready` 时，主进程会再走一次预热（等于重建子进程）才开会话 |
| `ready` | 可接受会话 | 允许发送 `SessionStart` |
| `unavailable` | 不可用（配置缺失、依赖未装） | 显示 `message`；启动阶段直接判启动失败；会话中不发 `SessionStart` |

- `progress` 可选，`0..100`；**主进程当前忽略它**（`ApplyState` 只读 `state` 与 `message`），写它不会有进度条。想告诉用户进展就写进 `message`。
- `message` 可选，面向用户的短句，**不得包含配置值**。
- **进程启动后必须先发一条 `ProcessState`**。主进程最多等 30 s 的 `ready`，超时按启动失败处理。
- ⚠️ **只有 `ProcessState(state="ready")` 会解除启动等待**。`Ready`（0x81）是**会话级**帧，`ManagedProcess` 收到它只把 `State` 改成 `Ready`，**不会**唤醒等待中的 `WaitForReadyAsync`。启动阶段只发 `Ready` 不发 `ProcessState(ready)`，主进程会一直等到 30 s 超时并判启动失败——而你的子进程其实已经就绪了。
- `unavailable` 会让等待立即失败并抛出，`message` 直接进日志与界面，必须写清原因。
- 主进程只保留最后一条状态，不累积历史。

### 4.2 `SessionStart`（0x01）

```json
{
  "protocolVersion": 2,
  "sessionId": "8f3c1d2a4b5e6f70a1b2c3d4e5f60718",
  "audio": { "sampleRate": 16000, "channels": 1, "format": "pcm_s16le", "chunkMs": 40 },
  "language": "zh",
  "hotwords": ["Sayinput", "白三明"]
}
```

| 字段 | 类型 | 必填 | 规则 |
| --- | --- | --- | --- |
| `protocolVersion` | Int32 | 是 | 必须为 `2`；不匹配回 `Failed(1005)` + `Closed` |
| `sessionId` | String | 是 | 不透明字符串，会话内唯一；当前主进程生成 32 位小写十六进制。子进程不得解析其格式 |
| `audio.sampleRate` | Int32 | 是 | 固定 `16000` |
| `audio.channels` | Int32 | 是 | 固定 `1` |
| `audio.format` | String | 是 | 固定 `pcm_s16le`（裸流，无 WAV 头） |
| `audio.chunkMs` | Int32 | 是 | 固定 `40` |
| `language` | String | 否 | 主进程主配置的映射结果：`zh` / `en` / `auto`。**不是完整 BCP-47**，其他值只会被转小写原样下传。`auto` 表示「不提示语种」 |
| `hotwords` | String[] | 否 | 来自主程序的热词偏置文本：按换行切分 → 去首尾空白 → 去重。**不做条数与长度限制**，子进程必须自行截断 |
| `persona` | String | 否 | 若由供应商承担整理则透传人格；**当前主进程不发送** |

`audio` 四项是**固定输出声明，不是协商项**。需要 8 kHz、需要 WAV 头、需要重采样的供应商，必须在子进程内部转换后再发往上游。四项与本表不符时回 `Failed(1006)` + `Closed`。

### 4.3 `AudioChunk`（0x02）

- 载荷 = 裸 PCM，**无头、无时间戳、无序号**。
- 帧长**恒定 1280 字节**：`16000 × 40 / 1000 × 2`，即 640 个有符号 16 位样本（单声道、小端）。
- 末尾不足一帧时由主进程**补零到 1280**，不会出现短帧。因此子进程可无条件按固定帧长解析。
- 主进程**不发送任何分段标记**：一场 `SessionStart`…`SessionEnd` 覆盖用户的一次完整输入，可能含多句。句子边界由上游自己判，子进程只需为每个上游句子分配递增的 `segmentId`（见 §4.5），不要向主进程询问段边界。

### 4.4 `Ready`（0x81）

```json
{ "sessionId": "8f3c1d2a4b5e6f70a1b2c3d4e5f60718", "upstream": "ready", "engine": "example-streaming" }
```

语义：**子进程已可与上游交换音频**。

- `engine` 填实际模型 ID，便于界面与日志核对。
- `sessionId` 须原样回填：下行每一帧的 `sessionId` 都要与本次 `SessionStart` 一致。主进程据它过滤迟到帧；不匹配的 `Partial` / `Final` / `Failed` / `Closed` 会被直接丢弃。**任一侧 `sessionId` 缺失时放行**（无法判定时宁可多收，避免误丢本会话终稿）——不要依赖这个宽容行为，该填就填。
- **主进程不等 `Ready` 就开始推音频**：发出 `SessionStart` 后立即开始送 `AudioChunk`。子进程必须在 `Ready` 之前**有界缓存**收到的音频，不得丢弃开头，也不得无限缓存。
- 建连常驻时 `Ready` 应在 `SessionStart` 后 10 ms 内返回；按会话建连时最长允许 5 s，超时回 `Failed(1004)` + `Closed`。
- **`Ready` 不解除启动等待**：它只设 `State = Ready`，不完成 `_ready` 信号。启动阶段的就绪 **只能靠 `ProcessState(ready)`** 宣告（见 §4.1）。两个帧名字像，作用完全不同，漏一个就是 30 s 空等。

### 4.5 `Partial`（0x82）

```json
{ "sessionId": "8f3c1d2a4b5e6f70a1b2c3d4e5f60718", "segmentId": 0, "seq": 3, "text": "今天下午三点" }
```

| 字段 | 说明 |
| --- | --- |
| `segmentId` | Int32，同一 `sessionId` 内从 `0` 递增，**由子进程分配**，不复用 |
| `seq` | Int32，同一 `segmentId` 内从 `0` 递增；`snapshot` 下同样必填（用于诊断） |
| `text` | **该段到目前为止的完整文本**（覆盖式快照） |

- 主进程按 `buffer[segmentId] = text` 整条替换，**禁止**指望它拼接增量。
- 因此 **`capabilities.partial` 必须声明 `snapshot`**。若上游只给增量，由子进程内部累积成快照后再下发；声明与实现不一致导致的渲染错误由子进程负责。
- 同一段可以发多条，允许内容不变（去重由子进程决定，主进程不做）。
- **每一段仍必须发 `Final`**。缺 `Final` 时：整段转写路径用最后一条快照兑底；实时路径丢掉草稿并退回整段转写（多一次完整往返，延迟明显变长）。两条路径都不应依赖兑底。

### 4.6 `Final`（0x83）

```json
{ "sessionId": "8f3c1d2a4b5e6f70a1b2c3d4e5f60718", "segmentId": 0, "seq": 5, "text": "今天下午三点开会。", "confidence": 0.94 }
```

- `text` 为该段**完整终稿**，不是增量。
- 与同段最后一条 `Partial` 内容可能相同；接收方按幂等覆盖处理。
- `seq` 为该段最后一条已发 `Partial` 的 `seq`；从未发过 `Partial` 时填 `-1`。
- `confidence` 可选，`0..1`；**主进程当前忽略它**，低于任何阈值都不会被丢掉。要按置信度过滤就在子进程内做；`confidence` 缺失也不会影响文本落盘。
- 一段只发一次 `Final`。

### 4.7 `Failed`（0x84）

```json
{ "code": 1003, "message": "upstream closed", "recoverable": false, "sessionId": "8f3c1d2a4b5e6f70a1b2c3d4e5f60718" }
```

| `code` | 名称 | 含义 | `recoverable` | 后续 |
| --- | --- | --- | --- | --- |
| `1001` | provider.connectFailed | 无法建立到上游的连接（DNS / 拒绝 / 代理） | 是 | `Failed` → `Closed(failed)` |
| `1002` | provider.authFailed | 鉴权失败（401 / 403） | 否 | `Failed` + `Closed`，需改配置 |
| `1003` | upstream.closed | 上游在会话中关闭连接 | 是 | `Failed`；已出文本仍有效，随后 `Closed` |
| `1004` | upstream.timeout | 鉴权或首个结果超时 | 是 | `Failed` + `Closed` |
| `1005` | protocol.versionMismatch | `protocolVersion` 不匹配 | 否 | `Failed` + `Closed` |
| `1006` | audio.formatUnsupported | 音频参数不被接受 | 否 | `Failed` + `Closed` |
| `1007` | provider.internal | 子进程内部异常 | 视情况 | `Failed` + `Closed` |
| `1008` | protocol.partialSemantics | `seq` 缺口/重复 | 否 | 主进程不产生该码，也不检测 `seq` |
| `1009` | provider.configInvalid | 配置校验失败 | 否 | 启动阶段用 `ProcessState(unavailable)`；会话中用本码 + `Closed` |


**主进程只用 `message`。** `code` 与 `recoverable` 都不参与分支：`SpeechStreamEvent.Failed` 携带的 `code` 只进日志，`recoverable` 字段没有任何消费点，`SpeechErrorCode.IsRecoverable` 只在子进程侧生成载荷时用来填本字段。

想让用户看懂发生了什么，`message` 必须自己写清「什么坏了 + 该改哪一项」，不能只写「失败」或原样抛上游英文报错。码值仍然要填对——它是日志里唯一的机器可读标识。

- `Failed` **不是**通道终止：本会话以随后的 `Closed` 结束，通道仍可承接下一次 `SessionStart`。
- `message` 面向用户，≤ 200 字符，**不得包含配置值、请求头或 Token**。

主进程对 `Failed` 的后续处理分三种，直接影响「该不该发 `Failed`」：

| 本段已得到文本 | 发过 `Failed` | 主进程结果 |
| --- | --- | --- |
| 有（`Final` 或 `Partial`） | 任意 | 用已得文本，不报错 |
| 无 | 是 | 报引擎故障，界面展示 `message` |
| 无 | 否 | 按空结果处理（等价「没听清」），**不判故障** |

因此：已识别出内容但收尾失败时，先发 `Final` 再发 `Failed` 也不会丢文本；但一个字都没出来时必须发 `Failed`，否则用户只会看到「没听清」，无法排查。

⚠️ **`Failed` 后面必须真的发 `Closed`**。主进程的事件流只在收到 `Closed`（或子进程 stdout EOF）时结束，**没有任何会话级超时**。只发 `Failed` 不发 `Closed`，`ProviderAsrEngine.TranscribeAsync` 的 `await foreach` 会一直挂着，用户看到的是流程停在那里，既没有结果也没有错误提示，比直接报错更糟。

### 4.8 `Closed`（0x85）

```json
{ "sessionId": "8f3c1d2a4b5e6f70a1b2c3d4e5f60718", "reason": "completed", "audioChunks": 137, "audioDropped": 0 }
```

| `reason` | 触发 |
| --- | --- |
| `completed` | 收到 `SessionEnd`，终稿已全部发出 |
| `aborted` | 收到 `Abort` |
| `failed` | 前置 `Failed` 之后 |
| `timeout` | 15 s 未收到任何上行帧 |

- `Closed` 是**会话终帧**：发送后不得再发该 `sessionId` 的任何帧。
- 主进程收到 `Closed` 只结束**当前会话**，不关闭进程；随后可发下一次 `SessionStart`。
- `audioChunks` / `audioDropped` 仅用于诊断。

### 4.9 `Ping` / `Pong`（0x05 / 0x86）

空载荷，无序号，无需配对计数。

- 契约要求：主进程周期发 `Ping`，子进程回 `Pong`。
- **当前主进程不发 `Ping`，也不因缺少 `Pong` 判故障**。仍需实现 `Ping → Pong`，以便未来启用时无需改子进程。
- **不要依赖 `Ping` 判断主进程存活**：存活判断用 §6 的 15 s 空闲看门狗。

## 5. 会话时序

```mermaid
sequenceDiagram
    participant P as 主进程
    participant C as 子进程
    participant S as 上游服务

    Note over C,S: 建连时机由子进程决定
    C-->>P: 0x80 ProcessState(warming)
    C-->>P: 0x80 ProcessState(ready)

    P->>C: 0x01 SessionStart
    P->>C: 0x02 AudioChunk（立即开始，不等 Ready）
    C-->>P: 0x81 Ready
    C->>S: 内部转换后上送
    S-->>C: 增量文本
    C-->>P: 0x82 Partial（覆盖式快照）

    P->>C: 0x03 SessionEnd
    Note over C: 补齐已上送音频的终稿
    C-->>P: 0x83 Final（逐段）
    C-->>P: 0x85 Closed(completed)
```

会话开始前主进程会**清空常驻下行通道里残留的事件**（上一次会话可能因取消提前结束，`Partial` / `Closed` 还躺在通道里）。

- 好处：上一会话的迟到帧不会污染本次。
- 代价：子进程在收到 `SessionStart` **之前**发出的任何 `Partial` / `Final` / `Failed` / `Closed` 也会被一并丢掉。

因此：**所有文本帧都必须在收到 `SessionStart` 之后才发**。`Ready` 也建议紧跟 `SessionStart` 发，不要提前。

取消路径：

```mermaid
sequenceDiagram
    participant P as 主进程
    participant C as 子进程

    P->>C: 0x04 Abort
    C-->>P: 0x85 Closed(aborted)
```

失败路径：

```mermaid
sequenceDiagram
    participant P as 主进程
    participant C as 子进程

    P->>C: 0x01 SessionStart
    C-->>P: 0x84 Failed(1001, recoverable=true)
    C-->>P: 0x85 Closed(failed)
    Note over P: 提示用户，退避后允许重试
```

配置不可用：

```mermaid
sequenceDiagram
    participant P as 主进程
    participant C as 子进程

    C-->>P: 0x80 ProcessState(unavailable, "缺少 apiKey")
    Note over P: 设置页显示原因；不拉起子进程或立即失败，不发 SessionStart
```

## 6. 子进程状态机

```mermaid
stateDiagram-v2
    [*] --> Booting
    Booting --> Warming: 启动
    Warming --> Ready: 初始化完成
    Warming --> Unavailable: 配置/依赖失败
    Unavailable --> [*]: 被 Kill
    Ready --> Idle: 等待会话
    Idle --> Idle: Ping / Pong
    Idle --> Streaming: SessionStart
    Streaming --> Streaming: AudioChunk / Partial
    Streaming --> Draining: SessionEnd
    Streaming --> Aborted: Abort
    Streaming --> Failed: 内部错误
    Draining --> Idle: Final* + Closed(completed)
    Aborted --> Idle: Closed(aborted)
    Failed --> Idle: Closed(failed)
    Streaming --> Idle: Closed(timeout)
    Idle --> [*]: stdin EOF
```

图中 `Ready` 是「已就绪」事实，`Idle` 是「就绪后等会话」的稳定态，两者不是两个并列状态。

不变量：

1. 同一时刻至多一个活动会话；`Idle` 之外收到 `SessionStart` 属协议错误。
2. `Ready` 之前收到的 `AudioChunk` 必须**缓存**（有界），不得丢弃；超出上限时丢**最新**帧并计数，保留前缀（丢开头会让整段偏移，比少几个字更糟）。
3. `Closed` 之后到下一次 `SessionStart` 之前的 `AudioChunk` 一律丢弃。
4. 每个 `sessionId` 只发一次 `Closed`。
5. **15 s 无上行帧**即视为主进程断流：有活动会话时发 `Closed(timeout)` 并释放上游；无会话时保持进程存活。
6. `stdin` 到达 EOF：收尾并退出，退出码 `0`。

## 7. `SessionEnd` 的收尾语义

`SessionEnd` 的语义是「**主进程不会再送音频**」，不是「立刻可以扔掉未完成的上游回合」。

必须做到：

1. 把本次会话已上送音频对应的上游终稿**等齐**后再发 `Closed`。实时供应商会把一段话自己切成多轮（多个 `final`），早一步收口只会拿到前半句。
2. **补尾静音**：主进程侧 VAD 的判句静音阈值是 500 ms，服务端同量级。补得比它短等于没补——服务端不判句尾、不发终稿，子进程只能耗尽预算用快照兜底，尾段反而丢失。

   具体时长要按上游的判句阈值标定，不要直接抄：现成实现里 `qianwen-asr` 实测 320 ms 无效、520 ms 起稳，因此**取 800 ms**（20 帧），并把它做成可配字段 `drainTimeoutMs` 一类的高级选项。上游判句阈值更长的，补得也要更长。
3. **设收尾预算上限**，超出后用最后一次快照作为终稿，**不得因超时丢掉已得到的文本**。

## 8. 背压与丢弃

| 方向 | 队列 | 溢出策略 |
| --- | --- | --- |
| 主进程下行事件（`Partial`/`Final`/`Closed`） | 无界 | 不丢弃，也不限制子进程写出速度 |
| 主进程上行音频（流式会话） | 有界 2000 帧（≈ 80 s） | **丢最新**并累加计数，绝不阻塞采集 |
| 主进程上行音频（整段转写） | 直接写入 `stdin`，无中间队列 | 无人限流，子进程必须自己控速 |
| 子进程内部音频队列 | 建议有界（≥ 一段长 + 余量） | **丢最新**并计数，绝不阻塞 `stdin` 读取 |
| `ProcessState` | 只留最后一条 | 新覆盖旧 |
| 帧缓冲 | 每帧独立 | 可用池化，1280 字节帧不进大对象堆 |

**音频可丢、文本不可丢**：阻塞上行会连带阻塞下行文本，而丢一帧音频只损失 40 ms 语音。

子进程侧若把音频通道做「丢旧」，会让已排队音频的时间连续性被破坏，定位问题更难；建议「丢新 + 计数」。

## 9. 参考实现（C#）

读取循环：

```csharp
static async Task ReadLoopAsync(Stream input, Func<byte, byte[], ValueTask> dispatch, CancellationToken ct)
{
    var header = new byte[5];
    while (!ct.IsCancellationRequested)
    {
        try
        {
            await input.ReadExactlyAsync(header, ct);
        }
        catch (EndOfStreamException)
        {
            return;                                  // 主进程关闭写端
        }

        var type = header[0];
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(1));
        if (length > MaxFrameLength)
        {
            throw new InvalidOperationException($"frame too large: {length}");
        }

        var payload = length == 0 ? Array.Empty<byte>() : new byte[length];
        if (length > 0)
        {
            await input.ReadExactlyAsync(payload, ct);   // 必须读满，不能只读一次
        }

        await dispatch(type, payload);
    }
}
```

写入循环：

```csharp
static async Task WriteFrameAsync(Stream output, byte type, ReadOnlyMemory<byte> payload, CancellationToken ct)
{
    var header = new byte[5];
    header[0] = type;
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(1), (uint)payload.Length);

    await output.WriteAsync(header, ct);
    if (!payload.IsEmpty)
    {
        await output.WriteAsync(payload, ct);
    }

    await output.FlushAsync(ct);                     // 必须
}
```

启动时把 `Console.Out` 重定向到 `stderr`，是防止第三方库污染 `stdout` 的唯一防线：

```csharp
var frameStream = Console.OpenStandardOutput();
Console.SetOut(Console.Error);                       // 此后任何 Console.WriteLine 都走 stderr
```

其他语言等价做法：把「日志」写入 `stderr` 句柄，把「帧」写入 `stdout` 句柄，两者不共用缓冲。

### 9.1 最小可用骨架

把上面几段拼起来，一个能通过启动检查、能接会话、能回文本的最小 `serve` 循环如下。缺任何一部分都会对应到 README 的故障表：

```csharp
// 1) 先抢下 stdout，再把 Console 全部导到 stderr
var stdout = Console.OpenStandardOutput();
using var stderr = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false))
{
    AutoFlush = true,
};
Console.SetError(stderr);
Console.SetOut(stderr);

// 2) 启动即报状态：不发 ready，主进程会等满 30 秒后判启动失败
await WriteFrameAsync(stdout, SpeechFrameType.ProcessState,
    JsonSerializer.SerializeToUtf8Bytes(new { state = "ready", message = "已就绪" }), ct);

// 3) 主循环
while (true)
{
    if (!await ReadFrameAsync(stdin, ct, out var type, out var payload)) return 0; // EOF

    switch (type)
    {
        case SpeechFrameType.SessionStart:
            start = JsonSerializer.Deserialize<SessionStartPayload>(payload)!;
            if (start.ProtocolVersion != SpeechFrameType.ProtocolVersion)
            {
                await FailAndCloseAsync(1005, "协议版本不匹配");
                break;
            }

            await UpstreamConnectAsync(start);          // SessionStart 之后才建连
            await WriteFrameAsync(stdout, SpeechFrameType.Ready,
                JsonSerializer.SerializeToUtf8Bytes(new { sessionId = start.SessionId }), ct);
            break;

        case SpeechFrameType.AudioChunk:
            await UpstreamSendAsync(payload);           // 1280 字节，固定帧长
            break;

        case SpeechFrameType.SessionEnd:
            await UpstreamDrainAsync();                 // 补齐终稿 + 补 800 ms 尾静音
            await WriteFrameAsync(stdout, SpeechFrameType.Closed,
                JsonSerializer.SerializeToUtf8Bytes(
                    new { sessionId = start.SessionId, reason = "completed" }), ct);
            break;

        case SpeechFrameType.Abort:
            await UpstreamAbortAsync();
            await WriteFrameAsync(stdout, SpeechFrameType.Closed,
                JsonSerializer.SerializeToUtf8Bytes(
                    new { sessionId = start.SessionId, reason = "aborted" }), ct);
            break;

        case SpeechFrameType.Ping:
            await WriteFrameAsync(stdout, SpeechFrameType.Pong, ReadOnlyMemory<byte>.Empty, ct);
            break;
    }
}
```

三个容易漏的点都在注释里：**先抢 `stdout`**、**启动即发 `ProcessState(ready)`**、**每个会话恰好一条 `Closed`**。

## 10. 进程生命周期

| 事件 | 主进程行为 |
| --- | --- |
| `stdout` 到达 EOF | 判定子进程死亡；在途会话按失败处理；下一次预热/转写时重新拉起 |
| `ProcessState(unavailable)` | 启动阶段：等待立即失败，本次不建会话；若启用了本地兜底引擎则回落进程内推理，否则报错。**不是永久停用**：后续按退避重试拉起（`5 s → 10 s → … → 60 s` 封顶） |
| 子进程崩溃后恢复 | 没有固定次数上限的自动重启循环，也**没有专设的重启任务**；真正生效的是「下一次预热/转写时重新拉起」 |
| 配置保存后 | 仅当 `asr.engine = provider` 时才重启：`Kill(entireProcessTree: true)` → 立即重启 → 重置退避计数 → 等 `ProcessState(ready)`。引擎为进程内推理时根本不会拉起子进程 |
| 主进程退出 | 先关闭 `stdin`，等待最多 2 s，超时 `Kill(entireProcessTree: true)` |

- **不做优雅退出等待**：配置变更直接杀进程树，避免「保存后还要等旧会话收尾」。因此子进程写盘必须原子，否则会留下半个文件。
- 必须使用整棵进程树终止，否则子进程拉起的辅助进程会残留。
- **禁止自动重放**：重启后不补发上一次会话音频，不重试未完成的副作用。

响应 `stdin` EOF 是子进程的义务：

```csharp
// 读到 EOF 即 return，走 finally 释放上游连接，退出码 0
if (!await ReadExactlyAsync(stdin, header, ct)) return;
```

## 11. 版本与兼容

| 变更 | 处理 |
| --- | --- |
| 新增帧类型 | 不升版本；旧端跳过未知帧 |
| 新增可选字段 | 不升版本；旧端忽略 |
| 新增 `capabilities` 取值 | 不升版本；未知取值按 `none` 降级 |
| 修改既有字段语义 | 升主版本；不兼容时 `Failed(1005)` |
| 删除字段 | 升主版本 |
| 修改帧头结构 | 升主版本，两端必须同步发布 |

当前无能力协商帧：能力由 manifest 静态声明，`SessionStart` 只携带单向 `protocolVersion` 供判等。

## 12. 实现硬性约定

1. `serve` 模式 `stdout` 只允许二进制帧；启动即把 `Console.Out` 重定向到 `stderr`。
2. CLI 模式 `stdout` 只允许单行结果 JSON；两种模式输出绝不混用。
3. 每帧写完立即 flush。
4. 上游网络连接 `NoDelay = true`，否则 Nagle + delayed ACK 会稳定吃掉 40 ms 且难复现。
5. 音频不做无谓重打包；需转码时在子进程内一次完成，不引入额外队列。
6. 读写各用独立异步任务；禁止持写锁等读。
7. `length` 分配前校验上限。
8. 不记录原始音频与识别文本。
9. 配置值不进任何输出。
10. 写盘必须原子（临时文件 + 原子替换）。
11. `seq` 必须如实递增。
