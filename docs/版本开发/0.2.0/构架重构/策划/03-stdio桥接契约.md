# stdio 桥接契约

主进程与供应商适配子进程之间的唯一通信契约。**本文件是两端实现的唯一依据**，任何一端偏离即视为缺陷。

manifest 结构、配置存储与 CLI 子命令契约见 [05-语音供应商manifest与CLI契约](./05-语音供应商manifest与CLI契约.md)；规划与决策背景见 [02-语音桥接子进程规划](./02-语音桥接子进程规划.md)。

| 项 | 值 |
| --- | --- |
| 协议版本 | `2` |
| 传输 | 匿名管道（stdin / stdout），同机父子进程 |
| 切帧 | 5 字节头 + 载荷，长度前缀，小端 |
| 交互模式 | 双向单向流，无请求/响应对，无 ack |
| 二进制安全 | 是，载荷不做转义、不加换行、不 base64 |
| 诊断通道 | stderr，可自由输出文本，永不解析为帧 |
| 配置传递 | 命令行 `--config <路径>`，不在协议内传配置 |

> 协议版本从 `1` 升到 `2` 的原因：新增 `0x80 ProcessState`、`Partial` 增加 `seq` 与声明式语义、音频格式由「两端固定」改为「主程序恒定、子进程转换」、配置移出协议。旧版本实现不得与 `2` 互通。

## 1. 适用范围与两种调用模式

本契约只约束 **serve 模式**。CLI 模式（`provider <command>`）的 stdout 语义完全不同，见 [05](./05-语音供应商manifest与CLI契约.md) §6。

| 模式 | 命令行 | stdout | 生命周期 |
| --- | --- | --- | --- |
| serve | `provider serve --config <path>` | **只允许本契约定义的二进制帧** | 常驻，主进程管理 |
| CLI | `provider <command> [--arg v] --config <path>` | **只允许单行结果 JSON** | 一次性，退出即结束 |

两种模式的 stdout 互斥，同一进程实例绝不能既输出帧又输出 JSON（硬性约定 8），主程序按是否带子命令区分。

## 2. 进程启动

```text
主进程 CreateProcess 子进程
  命令行                 = "<speechs>/<id>/<ridDir>/<entry> serve --config <configPath>"
  RedirectStandardInput  = true   // 主进程写 → 子进程读
  RedirectStandardOutput = true   // 子进程写 → 主进程读
  RedirectStandardError  = true   // 诊断，主进程读取后转日志（脱敏）
  UseShellExecute        = false
  CreateNoWindow         = true
```

- 可执行文件路径由 manifest 的 `entry` 解析得到；`entry` 首段等于当前 RID，解析后必须仍在 `speechs/<id>/<rid>/` 内（02 §5，05 §8 规则 6）。
- 子进程为自包含 Native AOT 单文件，不需要外部运行时；工作目录设为 `speechs/<id>/<rid>/`，保证相对资源可定位。
- 不使用提权启动，不继承不需要的环境变量。
- `--config` 为绝对路径，指向 `<用户数据目录>/providers/<id>/config.json`；文件不存在时主进程先写一份只含 manifest 默认值的文件。
- 主进程关闭 stdin（写端）即表示「不再有输入」，子进程应完成收尾并退出。
- 子进程退出时 stdout 到达 EOF，主进程据 EOF 判定死亡。

## 3. 帧格式

```text
 0        1                       5                         5+length
+--------+-----------------------+-------------------------+
| type   | length (UInt32 LE)    | payload                 |
| 1 byte | 4 bytes               | length bytes            |
+--------+-----------------------+-------------------------+
```

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `type` | Byte | 帧类型，见 §4 |
| `length` | UInt32 小端 | **仅载荷**的字节数，不含头部。`0` 合法 |
| `payload` | Byte[] | 二进制安全。长度必须**恰好**等于 `length` |

硬性规则：

1. `MaxFrameLength = 1 MiB`（`1048576`）。任一端读到超限 `length` 立即视为协议错误，终止并关闭通道，不得尝试分配内存。
2. 未知 `type`：接收方必须**跳过该帧载荷**并继续（前向兼容），仅在连续未知帧超过 100 个时判定协议错误。
3. 帧不可跨流边界拆分理解：一次 `Write` 不一定对应一次 `Read`，必须循环累加到 `length` 满。
4. `type` 高位约定：`0x0x` 为上行（主进程 → 子进程），`0x8x` 为下行（子进程 → 主进程）。收到反方向位段的帧属协议错误。

## 4. 帧类型

### 4.1 上行：主进程 → 子进程 stdin

| type | 名称 | 载荷 | 频率 | 可丢 |
| --- | --- | --- | --- | --- |
| `0x01` | `SessionStart` | UTF-8 JSON | 会话开始一次 | 否 |
| `0x02` | `AudioChunk` | 裸 PCM | 每 40 ms 一次 | **是** |
| `0x03` | `SessionEnd` | 空 | 会话正常结束一次 | 否 |
| `0x04` | `Abort` | 空 | 用户取消时一次 | 否 |
| `0x05` | `Ping` | 空 | 每 5 s 一次 | 是 |

### 4.2 下行：子进程 → 主进程 stdout

| type | 名称 | 载荷 | 频率 | 可丢 |
| --- | --- | --- | --- | --- |
| `0x80` | `ProcessState` | UTF-8 JSON | 状态变化时，可多次 | 否（仅保留最后一条） |
| `0x81` | `Ready` | UTF-8 JSON | 每会话一次 | 否 |
| `0x82` | `Partial` | UTF-8 JSON | 云端每增量一次 | 否 |
| `0x83` | `Final` | UTF-8 JSON | 每段一次 | 否 |
| `0x84` | `Failed` | UTF-8 JSON | 出错时 | 否 |
| `0x85` | `Closed` | UTF-8 JSON | 每会话一次，终帧 | 否 |
| `0x86` | `Pong` | 空 | 回应 Ping | 是 |

## 5. 载荷定义

所有 JSON 载荷为 **UTF-8 无 BOM**，键名小驼峰，**未知字段必须忽略**，**缺失可选字段按默认值处理**。

### 5.1 `ProcessState`（0x80）

```json
{ "state": "warming", "progress": 42, "message": "加载声学模型" }
```

| `state` | 含义 | 主进程行为 |
| --- | --- | --- |
| `warming` | 正在初始化（建连、加载模型、读缓存） | 显示进度；不得发送 `SessionStart` |
| `ready` | 可以接受会话 | 允许发送 `SessionStart` |
| `unavailable` | 不可用（配置缺失、依赖未安装） | 显示 `message`，不发 `SessionStart`；等待用户修配置后重启 |

- `progress` 可选，`0..100`；缺失表示不确定进度。
- `message` 可选，面向用户的短句，**不得包含配置值**。
- 进程启动后必须先发一条 `ProcessState`，此后每次状态变化各发一条。
- 主进程只保留最后一条有效状态，不做历史累积。

### 5.2 `SessionStart`（0x01）

```json
{
  "protocolVersion": 2,
  "sessionId": "8f3c1d2a4b5e6f70",
  "audio": { "sampleRate": 16000, "channels": 1, "format": "pcm_s16le", "chunkMs": 40 },
  "language": "zh",
  "hotwords": ["Sayinput", "白三明"],
  "persona": "small"
}
```

| 字段 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- |
| `protocolVersion` | Int32 | 是 | 必须为 `2`；不匹配回 `Failed(1005)` 并 `Closed` |
| `sessionId` | String | 是 | 16 位小写十六进制，会话内唯一；同一时刻只允许一个活动会话 |
| `audio.sampleRate` | Int32 | 是 | 固定 `16000`，其他值回 `Failed(1006)` |
| `audio.channels` | Int32 | 是 | 固定 `1` |
| `audio.format` | String | 是 | 固定 `pcm_s16le`（裸流，无 WAV 头） |
| `audio.chunkMs` | Int32 | 是 | 固定 `40` |
| `language` | String | 否 | BCP-47，默认 `zh` |
| `hotwords` | String[] | 否 | 热词偏置，最大 200 条，每条 ≤ 32 字符 |
| `persona` | String | 否 | 若供应商承担整理，透传人格标识；否则忽略 |

`audio` 四项是**主进程的固定输出声明**，不是协商项。需要 8 kHz、需要 WAV 头、需要重采样的供应商，必须在子进程内部转换后再发往云端（02 §9 D7）。

### 5.3 `AudioChunk`（0x02）

- 载荷 = 裸 PCM，**无头部、无时间戳、无序号**。
- 每帧固定 `sampleRate * chunkMs / 1000 * 2` = **1280 字节**。
- 除最后一帧外不得短于 1280；最后一帧可为任意偶数长度（≥ 0）。
- 字节序小端，有符号 16 位，单声道。
- **段边界由主进程决定**（VAD 在主进程侧）：子进程不得自行判断句子结束，只在收到 `SessionEnd` / `Abort` 时收尾。

> **`SessionEnd` 的语义是「主进程不会再送音频」，不是「立刻可以扔掉未完成的上游回合」。**
> 子进程必须把本次会话已上送的音频对应的上游终稿等齐后再发 `Closed`：
> 实时供应商会把一段话自己切成多轮（多个 `final`），早一步收尾就会只拿到前半句。
> 具体做法由供应商自己决定（补尾静音、按轮数等齐、超时兜底），但**超时兜底只能用最后快照，
> 不得因超时丢掉已得到的文本**。参见 [2026-12-05 常驻通道关闭与多轮终稿丢失修复](../记录/2026-12-05-常驻通道关闭与多轮终稿丢失修复.md)。
>
> **补尾静音必须长于服务端 VAD 的判句静音阈值。** 主进程侧 VAD 用 `MinSilenceDuration = 0.5f`，
> 同一模型在服务端也是同一量级；补得比它短，等于没补——服务端一直不判句尾、不发终稿，
> 子进程只能耗尽收尾预算后用快照兜底，反而把已识别的尾段丢掉（实测 320 ms 无效、520 ms 起稳、取 800 ms）。
> 注意“音频自带尾静音”的情况会掩盖这个问题：长句末尾本就安静，短句末尾仍在发声时才会暴露。
> 参见 [2026-12-05 Linux 部署更新与尾静音取值修正](../记录/2026-12-05-Linux部署更新与尾静音取值修正.md)。

### 5.4 `Ready`（0x81）


```json
{ "sessionId": "8f3c1d2a4b5e6f70", "upstream": "ready", "engine": "qwen3-asr-stream" }
```

语义：**子进程已可与供应商交换音频**。主进程在收到 `Ready` 之前不得发送 `AudioChunk`。

- 连接常驻策略下（子进程内部实现，02 §9 D6），`Ready` 应在 `SessionStart` 后 **10 ms 内**返回。
- 按会话建连策略下，`Ready` 在鉴权成功后返回，最长允许 **5 s**；超时由子进程回 `Failed(1004)`。

### 5.5 `Partial`（0x82）

```json
{ "sessionId": "8f3c1d2a4b5e6f70", "segmentId": 3, "seq": 0, "text": "今天下午三点" }
```

| 字段 | 说明 |
| --- | --- |
| `segmentId` | Int32，同一 `sessionId` 内从 `0` 递增，**由子进程分配**，不复用 |
| `seq` | Int32，同一 `segmentId` 内从 `0` 递增；`snapshot` 模式下同样必填，仅用于诊断与乱序检测 |
| `text` | 文本内容，语义由 manifest `capabilities.partial` 决定 |

`capabilities.partial` 三种取值：

| 值 | `text` 语义 | 主进程渲染 | 主进程校验 |
| --- | --- | --- | --- |
| `snapshot`（默认） | 该段到目前为止的**完整文本快照** | `buffer[segmentId] = text` | `seq` 必须严格递增；**禁止拼接** |
| `delta` | **增量片段**，需按 `seq` 顺序累加 | `buffer[segmentId] += text` | `seq` 必须从 `0` 连续、无缺口、无重复；缺口即 `Failed(1008)` |
| `none` | 不发 `Partial` 帧 | 只等 `Final` | 收到 `Partial` 即忽略并计数 |

- 若云端只提供增量而 manifest 声明 `snapshot`，由**子进程**内部累积成快照后下发。声明与实现不一致导致的渲染错误由子进程负责。
- `Final` 的 `text` 恒为该段**完整终稿**，与 partial 模式无关；主进程以 `Final` 覆盖该段全部内容。

### 5.6 `Final`（0x83）

```json
{ "sessionId": "8f3c1d2a4b5e6f70", "segmentId": 3, "seq": 7, "text": "今天下午三点开会。", "confidence": 0.94 }
```

- `text` 为该段**完整终稿**（不是增量）。
- 与同 `segmentId` 的最后一个 `Partial` 内容可能相同，接收方须可重复处理（幂等覆盖）。
- `seq` 为该段最后一个已发 `Partial` 的 `seq`；若从未发过 `Partial`，填 `-1`。
- `confidence` 可选，`0..1`；缺失表示供应商未提供，主进程按「接受」处理。
- 一段只发一次 `Final`。

### 5.7 `Failed`（0x84）

```json
{ "code": 1003, "message": "upstream closed", "recoverable": false, "sessionId": "8f3c..." }
```

| `code` | 名称 | 含义 | `recoverable` | 会话后续 |
| --- | --- | --- | --- | --- |
| `1001` | `provider.connectFailed` | 无法建立到供应商的连接（DNS / 拒绝 / 代理） | 是 | 发 `Failed` 后立即 `Closed` |
| `1002` | `provider.authFailed` | 鉴权失败（401 / 403） | 否 | 发 `Failed` + `Closed`，需改配置 |
| `1003` | `upstream.closed` | 供应商在会话中关闭连接 | 是 | 发 `Failed`，已出文本仍有效，随后 `Closed` |
| `1004` | `upstream.timeout` | 鉴权或首个结果超时 | 是 | 发 `Failed` + `Closed` |
| `1005` | `protocol.versionMismatch` | `protocolVersion` 不匹配 | 否 | 发 `Failed` + `Closed` |
| `1006` | `audio.formatUnsupported` | 音频参数不被接受 | 否 | 发 `Failed` + `Closed` |
| `1007` | `provider.internal` | 子进程内部异常 | 视情况 | 发 `Failed` + `Closed` |
| `1008` | `protocol.partialSemantics` | `seq` 缺口/重复，或与实际 partial 模式不符 | 否 | 发 `Failed` + `Closed` |
| `1009` | `provider.configInvalid` | 启动时配置校验失败（缺必填、类型不符） | 否 | 启动阶段以 `ProcessState(unavailable)` 表达；会话中则以本码 `Failed` + `Closed` |

`Failed` **不是**整条通道的终止：本会话以随后的 `Closed` 结束，通道仍可承接下一次 `SessionStart`。

`message` 面向用户，**不得包含配置值、请求头或 Token**（硬性约定 7）。

### 5.8 `Closed`（0x85）

```json
{ "sessionId": "8f3c1d2a4b5e6f70", "reason": "completed", "audioChunks": 137, "audioDropped": 0 }
```

| `reason` | 触发 |
| --- | --- |
| `completed` | 收到 `SessionEnd`，终稿已全部发出 |

| `aborted` | 收到 `Abort` |
| `failed` | 前置 `Failed` 之后 |
| `timeout` | 15 s 未收到任何上行帧 |

`Closed` 是**会话终帧**：发送后子进程不得再发送该 `sessionId` 的任何帧。收到 `Closed` 后主进程可发送下一次 `SessionStart`。

> **主进程实现约束**：`Closed` 只结束**当前会话**，恒不意味着子进程 stdout 已 EOF。
> 主进程的常驻下行读循环与事件通道必须持续存活到进程退出、协议错误或取消；
> 把 `Closed` 当做读循环的退出信号，会让后续每个会话的 `WaitToReadAsync` 立即返回 false、
> 一个事件也拿不到，转写被静默当成空结果（表现为「第一句能识别，之后每句都说没听清」）。
> 同理，开新会话前必须清空通道里属于上一个会话的残留帧，并按 `sessionId` 过滤。
> 依据：[2026-12-05 常驻通道关闭与多轮终稿丢失修复](../记录/2026-12-05-常驻通道关闭与多轮终稿丢失修复.md)。


`audioChunks` / `audioDropped` 用于验证背压策略是否触发，只用于诊断。

### 5.9 `Ping` / `Pong`（0x05 / 0x86）

空载荷，无序号，无需配对计数。

- 主进程每 5 s 发一次 `Ping`（无会话时也发，用于探活）。
- 子进程收到任意上行帧即刷新计时，**15 s** 无上行帧则视为上游断流：发出 `Closed(reason=timeout)`（若有活动会话）并释放供应商连接。
- 子进程收到 `Ping` 回 `Pong`；主进程不因缺 `Pong` 立即判定故障，但连续 3 次缺失视为卡死，进入 Kill 重启流程（§10）。

## 6. 会话时序

正常路径：

```mermaid
sequenceDiagram
    participant P as 主进程
    participant C as 子进程
    participant S as 供应商

    Note over C,S: 建连时机由子进程决定（不属本契约）
    C-->>P: 0x80 ProcessState(warming, 0)
    C-->>P: 0x80 ProcessState(ready)

    P->>C: 0x01 SessionStart
    C-->>P: 0x81 Ready

    loop 录音期间，每 40 ms
        P->>C: 0x02 AudioChunk (1280B)
        C->>S: 封装后上送
        S-->>C: 增量文本
        C-->>P: 0x82 Partial (segmentId, seq, text)
    end

    P->>C: 0x05 Ping
    C-->>P: 0x86 Pong

    P->>C: 0x03 SessionEnd
    S-->>C: 终稿
    C-->>P: 0x83 Final (逐段，完整文本)
    C-->>P: 0x85 Closed (completed)
```

取消路径：

```mermaid
sequenceDiagram
    participant P as 主进程
    participant C as 子进程

    P->>C: 0x04 Abort
    C-->>P: 0x85 Closed (aborted)
```

失败路径：

```mermaid
sequenceDiagram
    participant P as 主进程
    participant C as 子进程

    P->>C: 0x01 SessionStart
    C-->>P: 0x84 Failed (1001, recoverable=true)
    C-->>P: 0x85 Closed (failed)
    Note over P: 提示用户，退避后允许重试
```

配置缺失导致不可用：

```mermaid
sequenceDiagram
    participant P as 主进程
    participant C as 子进程

    C-->>P: 0x80 ProcessState(unavailable, message="缺少 apiKey")
    Note over P: 设置页高亮「去配置」，不发 SessionStart
```

## 7. 会话状态机

子进程侧：

```mermaid
stateDiagram-v2
    [*] --> Booting
    Booting --> Warming: 启动
    Warming --> Ready: 初始化完成
    Warming --> Unavailable: 校验失败 / 依赖缺失
    Unavailable --> [*]: Kill
    Ready --> Idle: 等待会话
    Idle --> Streaming: SessionStart
    Idle --> Idle: Ping / Pong
    Streaming --> Streaming: AudioChunk / Partial
    Streaming --> Draining: SessionEnd
    Streaming --> Aborted: Abort
    Streaming --> Failed: Failed
    Draining --> Idle: Final* + Closed(completed)
    Aborted --> Idle: Closed(aborted)
    Failed --> Idle: Closed(failed)
    Streaming --> Idle: Closed(timeout)
    Idle --> [*]: stdin EOF
```

主进程侧对同一通道的视角：

```mermaid
stateDiagram-v2
    [*] --> Spawning
    Spawning --> Warming: 收到 ProcessState(warming)
    Spawning --> Ready: 收到 ProcessState(ready)
    Warming --> Ready: 收到 ProcessState(ready)
    Warming --> Unavailable: 收到 ProcessState(unavailable)
    Ready --> InSession: 发送 SessionStart
    InSession --> Ready: 收到 Closed
    InSession --> Dead: EOF
    Ready --> Dead: EOF / 3 次无 Pong
    Unavailable --> Dead: Kill
    Dead --> Spawning: 退避重启（≤ 5 次）
```

不变量：

1. 同一时刻至多一个活动会话；`Idle` 之外的 `SessionStart` 属协议错误。
2. `Ready` 之前到达的 `AudioChunk` 必须丢弃并计数，不得缓存。
3. `Closed` 之后到下一次 `SessionStart` 之前的上行帧一律丢弃。
4. 未收到 `ProcessState(ready)` 之前，主进程不得发送 `SessionStart`。
5. 状态迁移必须有单元测试覆盖（对应 AGENTS.md 硬约束 6）。

## 8. 背压与丢弃

| 方向 | 队列 | 溢出策略 |
| --- | --- | --- |
| 上行音频 | 有界，容量 32 帧（≈ 1.28 s） | **丢最旧**，累加 `audioDropped`，绝不阻塞读取 |
| 下行文本 | 有界，容量 256 帧 | 绝不丢弃：短暂阻塞子进程的文本写出（可阻塞，因音频侧已解耦） |
| `ProcessState` | 只留最后一条 | 新状态覆盖旧状态 |
| 帧编码缓冲 | 每帧独立分配 | 用 `ArrayPool<byte>`，1280 字节帧不上大对象堆 |

**音频可丢、文本不可丢**（02 §9 D5）：阻塞上行会连带阻塞下行文本，而丢一帧音频只损失 40 ms 语音。

主进程侧同样约束：`SendAudioAsync` 在采集回调中**不得同步阻塞采集线程**；队列满时丢弃并计数。

## 9. 实现硬性约定

违反任一条即视为实现缺陷，评审驳回。

1. **serve 模式 stdout 只允许二进制帧**。子进程任何 `Console.WriteLine`、日志、未捕获异常输出一律走 stderr；启动即 `Console.SetOut(stderr)` 加固，防止第三方库污染。
2. **CLI 模式 stdout 只允许单行结果 JSON**。两种模式的输出绝不能混用（见 05 §6）。
3. **每帧写完立即 flush**。禁止攒批：管道块缓冲下攒批等于凭空增加延迟。
4. **底层网络连接必须 `NoDelay = true`**。否则 Nagle + delayed ACK 会稳定吃掉 40 ms，且难以复现。
5. **音频不做无谓重打包**。需转码时在子进程内完成，一次性处理，不引入额外队列。
6. **读写各自独立异步任务**。禁止持有写锁时等待读，避免双向缓冲满导致死锁。
7. **`length` 分配前校验**。超过 `MaxFrameLength` 直接终止，不分配内存。
8. **不记录原始音频与文本**。stderr 只打帧类型、长度、耗时、错误码。
9. **配置值不进任何输出**。`message`、stderr、异常文本一律不得包含配置值、请求头或 Token；主进程侧另有正则脱敏兜底（02 §6.4）。
10. **写盘必须原子**。临时文件 + 原子替换；禁止原地覆盖可能被 Kill 截断的文件。
11. **`seq` 必须如实递增**。`delta` 模式下跳号会让主进程直接 `Failed(1008)`。

参考读取循环：

```csharp
static async Task ReadLoopAsync(Stream input, Func<byte, ReadOnlyMemory<byte>, ValueTask> dispatch, CancellationToken ct)
{
    var header = new byte[5];
    while (!ct.IsCancellationRequested)
    {
        try { await input.ReadExactlyAsync(header, ct); }
        catch (EndOfStreamException) { return; }              // 对端关闭写端

        var type = header[0];
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(1));
        if (length > MaxFrameLength) throw new BridgeProtocolException($"frame too large: {length}");

        if (length == 0) { await dispatch(type, ReadOnlyMemory<byte>.Empty); continue; }

        var buffer = ArrayPool<byte>.Shared.Rent((int)length);
        try
        {
            await input.ReadExactlyAsync(buffer.AsMemory(0, (int)length), ct);
            await dispatch(type, buffer.AsMemory(0, (int)length));
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
```

参考写入循环：

```csharp
static async Task WriteFrameAsync(Stream output, byte type, ReadOnlyMemory<byte> payload, CancellationToken ct)
{
    var header = new byte[5];
    header[0] = type;
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(1), (uint)payload.Length);
    await output.WriteAsync(header, ct);
    if (!payload.IsEmpty) await output.WriteAsync(payload, ct);
    await output.FlushAsync(ct);                              // 必须
}
```

`Partial` 累积的参考实现（主进程侧，按 manifest 声明分支）：

```csharp
// SnapshotMode.Snapshot
buffer[segmentId] = text;

// SnapshotMode.Delta
if (seq != expectedSeq[segmentId]) throw new BridgeProtocolException("partial seq gap");
buffer[segmentId] = (buffer.GetValueOrDefault(segmentId) ?? string.Empty) + text;
expectedSeq[segmentId]++;
```

## 10. 进程生命周期与重启

| 事件 | 主进程行为 |
| --- | --- |
| 读 stdout 遇 EOF | 判定子进程死亡；在途会话按失败处理 |
| `ProcessState(unavailable)` | 不重启，不重试；UI 显示 `message` 并引导去设置页 |
| 连续 3 次 `Ping` 无 `Pong` | 判定卡死，`Kill(entireProcessTree: true)` 后重启 |
| 子进程退出码非 0 | 记录 stderr 尾部 64 行到诊断日志（脱敏后） |
| 重启策略 | 指数退避 `0.2s → 0.4s → 0.8s → 1.6s → 3.2s`，上限 5 s，**最多连续 5 次** |
| 连续 5 次失败 | 停止重启，UI 显示「语音服务不可用」，允许用户手动重试 |
| 配置保存后 | `Kill(entireProcessTree: true)` → 立即重启（**重置退避计数**）→ 等待 `ProcessState(ready)` |
| 主进程退出 | 先关闭 stdin，等待 **300 ms**，超时 `Kill(entireProcessTree: true)` |

强制重启规则（02 §9 D12）：

- 配置变更**不做优雅退出等待**：直接 `Kill(entireProcessTree: true)`，避免「保存后还要等旧会话收尾」。
- 必须使用 `entireProcessTree: true`，否则子进程自己拉起的辅助进程会残留。
- 由此要求子进程写盘原子（硬性约定 10）；否则 Kill 会留下半个文件。

**禁止自动重放**：重启后不补发上一次会话的音频，不重试未完成的回填动作。副作用类操作（粘贴、播报）一律由用户重新触发。

## 11. 版本与兼容

| 变更类型 | 处理 |
| --- | --- |
| 新增帧类型 | 不升版本；旧端按「跳过未知帧」处理 |
| 新增可选字段 | 不升版本；旧端忽略 |
| 新增 `capabilities` 取值 | 不升版本；主程序遇到未知取值按 `none` 降级并记诊断 |
| 修改既有字段语义 | 升主版本；不兼容时 `Failed(1005)` |
| 删除字段 | 升主版本 |
| 修改帧头结构 | 升主版本，且必须两端同步发布 |

当前无能力协商帧：manifest 静态声明能力，`SessionStart` 携带单向 `protocolVersion` 判等即可。引入多版本并存需求时再追加 `0x00` `Hello` 帧做双向协商（02 §9 D9 已明确不做动态协商兜底）。

## 12. 与其他文档的关系

| 文档 | 关系 |
| --- | --- |
| [02-语音桥接子进程规划](./02-语音桥接子进程规划.md) | 上游规划；本文件是其 §9 决策的落地契约 |
| [05-语音供应商manifest与CLI契约](./05-语音供应商manifest与CLI契约.md) | manifest 结构、配置存储、`capabilities.partial` 声明、CLI 模式契约 |
| [01-模块替换方案](./01-模块替换方案.md) | 通用能力代理的 IPC 草案；本契约只复用其进程启动与 stderr 约定 |
| `docs/项目总纲/策划/04-模块详细设计.md` | `ISpeechStreamClient` 端口定稿后需回写 |
| `docs/项目总纲/策划/02-系统架构设计.md` | 新增子进程后需登记模块编号 |
