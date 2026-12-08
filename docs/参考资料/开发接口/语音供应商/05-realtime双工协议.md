# realtime 双工协议

版本 `1`。本文定稿主程序与实时音频 Provider 子进程之间的会话标识和 IPC 契约，供 0.2.1 助理模式实施。ASR 的 [03-stdio帧协议](./03-stdio帧协议.md) 保持不变；发现、产物和配置继续沿用 [01](./01-接入与产物.md)、[02](./02-manifest规范.md)、[04](./04-命令行与配置.md)。上游依据见[官方接口摘录](../../../版本开发/0.2.1/会话编排/策划/02-实时语音供应商官方文档摘录.md)。

## 1. 范围与硬约束

- 一个 Provider 进程同一时刻至多一个实时会话。会话从 `SessionOpen` 开始，到唯一 `Closed` 结束；没有 ASR `SessionEnd`、补尾静音或 `Final` 段落语义。
- stdin/stdout 双向独立读写。Provider 映射上游协议、音视频和工具事件，并负责下行音频的本地播放（待播队列、播放设备、播放回执与播放参考均为 Provider 内部行为）；不操作麦克风，不执行工具实现。
- `serve` stdout 只有帧；日志只写 stderr，配置仍由 `--config <绝对路径>` 传入。任何日志、错误和 CLI 输出不得泄露密钥、音频或完整工具参数。
- 上游模型 ID、上游 session ID、response ID、run ID 不进入主程序领域模型。Provider 保存映射，主程序只使用本协议的标识。
- 共享 `RealtimeProtocol` 程序集只包含版本化 DTO、帧编解码和源生成 JSON 元数据；Domain/Application 不引用它。进程宿主在 Infrastructure 做 IPC 与领域事件转换。

## 2. 标识、代次与生命周期

| 字段 | 类型与格式 | 创建与作用域 | 失效或复用规则 |
| --- | --- | --- | --- |
| `sessionId` | 32 位小写十六进制 | 主程序在 `SessionOpen` 创建；全局代次凭据 | 挂断/切模式先失效；之后拒绝该 ID 的新调用，丢弃其迟到事件。永不复用 |
| `responseId` | 1..128 字符，ASCII 可见字符 | Provider 在同一 session 内创建单调递增的 `r00000001` 等形式 | 对应一次模型回复；不跨会话或供应商复用 |
| `turnId` | 1..128 字符，规则同上 | Provider 创建 `t00000001` 等；标识上游 turn/run 所对应的输出代次 | 一个 response 可有多个 turn；一个 turn 仅属一个 response。取消/打断后失效 |
| `callId` | 1..128 字符，规则同上 | 上游有 ID 时 Provider 原样保留；无 ID 时生成 `c` + GUID `N` | 仅在同一 session 内去重；结果必须绑定原 session/response/call；关闭后不得执行 |
| `chunkId` | Int64；无片段时 -1，否则非负 | Provider 在 response 内从 0 递增；仅 MOSS 等有片段回执的适配需要 | 用于 Provider 内部播放回执，不跨 IPC，不做音频排序依据；同一片段不得重复完成 |
| `OutputGeneration` | Provider 内部非负整数 | Provider 按 session/turn 生成，反映 Provider 本地实际播放代次 | 不写入 IPC；IPC 使用 response/turn，不能用上游 response ID 替代。打断或取消后 Provider 使该代次失效，据此拒收迟到音频帧 |

字符串 ID 比较使用序号区分大小写；不能解析成数字、推断上游格式或把上游会话 ID 当 `sessionId`。`responseId`/`turnId` 由 Provider 用固定宽度零填充格式生成（`r`/`t` + 8 位十进制），按序号字符串比较即代次序，主程序据此过滤迟到回复；`callId` 为不透明标识，只按相等去重，不比较大小。千问用 `response_id` 对应 response，用 `(response_id,item_id,content_index)` 对应 turn；MOSS 用 `run_id/turn_id` 对应 turn，并维护所属 response。上游工具 `response_id` 与音频 `run_id` 不得假定等值。

主程序对每个 session 保留已见 call ID 及有限结果缓存；重复调用回送同一结果，不再次执行。新会话不复用旧缓存。过期 session、非当前 response/turn 的字幕静默丢弃并计数。

## 3. 传输、帧边界与通用规则

沿用 1 字节类型 + 4 字节小端载荷长度，长度只含载荷。每帧写完立即 flush；流读取须循环填满头部和载荷，一次 read 不等于一帧。未知类型跳过载荷，连续超过 100 个为协议错误；反方向、截断、非法 JSON 或超长帧终止通道。

| 项 | 值 |
| --- | --- |
| 协议版本 | `1`，独立于 ASR v2 和 manifest 结构版本 |
| 最大载荷 | `1048576` 字节，先验证再分配 |
| JSON | UTF-8 无 BOM、小驼峰；未知字段忽略；显式 null 不视为省略 |
| 上行音频 | 裸 PCM S16LE，16 kHz、单声道、20 ms，固定 640 字节 |
| 帧内标识 | 控制 JSON 有 sessionId；音频有 48 字节固定头 + ID + PCM |
| 限制 | session 参数、工具参数/结果 UTF-8 各不超过 65536 字节，ID/名称各不超过 128 字节，字幕不超过 32768 字节 |

超出上表长度限制的字段视为非法载荷。接收方按发送方向处理：主程序发出的非法载荷由 Provider 终止通道并退出（主程序按 stdout EOF 回收进程）；Provider 发出的非法载荷由主程序终止通道并杀进程树，均不再发送 Failed/Closed。帧头长度超过最大载荷同样终止通道，且先验证再分配。

进程启动时 Provider 先发 `ProcessState(warming)`，完成后发 `ProcessState(ready)`；配置不可用发 `ProcessState(unavailable)`，消息不得含配置值。主程序最多等 30 秒 ready；会话建连最多等 5 秒，超时 `Failed` 后 `Closed`。只有进程 ready 不等于上游会话 ready。

## 4. 帧类型与载荷

类型不复用 ASR 的号段；高半字节仍表示方向。

| type | 名称 | 方向 | 载荷 |
| --- | --- | --- | --- |
| `0x10` | SessionOpen | 主→Provider | 版本、session、输入音频、outputEnabled、voiceId、instructions、工具描述对象数组 |
| `0x11` | InputAudio | 主→Provider | `AudioHeader` + 640 字节 PCM；header 只有 sessionId |
| `0x12` | InputState | 主→Provider | `enabled`；只控制输入，不结束会话 |
| `0x13` | ToolResult | 主→Provider | session/response/call、success、output/error |
| `0x14` | InterruptOutput | 主→Provider | session/response；显式取消当前回复，非上游打断回显 |
| `0x15` | SessionClose | 主→Provider | session、reason；停止整个会话 |
| `0x18` | Ping | 主→Provider | 空；契约保留，收到即回 `Pong`，首版不做周期保活与超时判死 |
| `0x90` | ProcessState | Provider→主 | state/progress/message |
| `0x91` | Ready | Provider→主 | session、engine、协商后的能力 |
| `0x93` | Caption | Provider→主 | session/response/turn、seq、phase、text |
| `0x94` | OutputInterrupted | Provider→主 | session/response/turn、reason；Provider 已清空本地待播并停止播放的通知 |
| `0x95` | ResponseDone | Provider→主 | session/response、status |
| `0x96` | ToolCall | Provider→主 | session/response/call、name、arguments JSON 字符串 |
| `0x97` | Failed | Provider→主 | session 可空、code/message/recoverable |
| `0x98` | Closed | Provider→主 | session、reason、输入/输出丢弃计数 |
| `0x99` | Pong | Provider→主 | 空 |

0x16/0x17/0x92 已废弃，类型号保留不复用，收到按未知帧处置（§3 跳过载荷并计数）。`OutputInterrupted.reason` 为枚举 `upstreamInterrupted`（上游打断）/ `explicitCancel`（响应 0x14 显式取消）。

音频固定头共 48 字节：偏移 0 为 32 字节 sessionId ASCII；32 为 UInt32 小端 responseId UTF-8 长度；36 为 UInt32 小端 turnId UTF-8 长度；40 为 Int64 小端 chunkId。随后依次是 responseId、turnId 和 PCM，无保留字节。IPC 上的音频帧仅 `InputAudio`，responseId/turnId 与 chunkId 字段仅服务于上行（长度 0、chunkId=-1）；chunkId 语义移入 §5 Provider 内部播放回执约束。校验规则：

- `InputAudio`：responseId 与 turnId 长度必须为 0，chunkId 必须为 -1，载荷总长恰为 48+640；任何一项不符即协议错误。

sessionId 格式不符、长度字段与实际载荷不符或 PCM 长度不符，一律协议错误。

`SessionOpen` 必须含 `protocolVersion=1`、sessionId、`inputAudio={sampleRate:16000,channels:1,format:"pcm_s16le",chunkMs:20}`、`outputEnabled` 和工具描述对象数组 `tools`。工具项是供应商无关 JSON Schema 描述 `{name,description,parameters}`：`name` ≤128 字节，`parameters` 为 JSON 对象而非字符串。`voiceId` 不透明，缺失采用 Provider 默认；`instructions` 可空。Provider 不修改工具默认或约束。`outputEnabled` 为布尔，默认 `true`，控制 Provider 是否本地播放下行音频；`false` 时 Provider 不播放，也不得向上游声明播放参考需求，收到的下行音频直接丢弃并计数（计入 Closed.outputDropped），Caption 照常上送，字幕展示不受影响。下行播放格式为 Provider 内部约束（见 §5），不在 SessionOpen 中另行声明；输入方向开关由 `InputState.enabled` 表达，两者相互独立。最小示例：

```json
{
  "protocolVersion": 1,
  "sessionId": "0123456789abcdef0123456789abcdef",
  "inputAudio": { "sampleRate": 16000, "channels": 1, "format": "pcm_s16le", "chunkMs": 20 },
  "voiceId": "longanqian_v3.1",
  "outputEnabled": true,
  "tools": [{ "name": "hang_up", "description": "结束当前助理通话", "parameters": { "type": "object", "properties": {}, "additionalProperties": false } }]
}
```

MOSS 下行 48 kHz PCM 由 Provider 重采样为 24 kHz 后本地播放，千问原生 24 kHz 可直接入队播放。

`Ready.capabilities` 为对象，两键均必填、均为布尔：

| 键 | 含义 | `true` 时 |
| --- | --- | --- |
| `inputAudio` | 上游支持上行音频输入 | 主程序可发送 `InputAudio` |
| `outputAudio` | 上游支持下行音频输出且 Provider 本地播放可用 | Provider 本地播放下行音频 |

未知键忽略；主程序不猜测供应商行为。播放回执与播放参考为 Provider 对上游的内部适配事项（MOSS 需要、千问不需要，由 Provider 自行处理），主程序不再感知。`inputAudio`/`outputAudio` 为 `false` 时设置页显示对应方向的能力限制。最小 Ready 示例：

```json
{
  "sessionId": "0123456789abcdef0123456789abcdef",
  "engine": "qwen-realtime",
  "capabilities": { "inputAudio": true, "outputAudio": true }
}
```

`Caption.phase` 为 `partial`/`final`；`seq` 在同一 response/turn 从 0 递增。千问把增量聚合为快照；MOSS 使用快照；final 为完整终稿。没有字幕不影响音频。缺必要上游归属信息的字幕丢弃，不伪造 ID。

`ToolCall.arguments` 必须是合法 JSON 对象文本；增量只在 Provider 内部聚合，仅完整事件上送。`ToolResult.output` 为 UTF-8 JSON 文本，失败时 `success=false` 且 `error.code/message` 必填。主程序验证会话、名称、参数、大小、重复调用和超时，Provider 不执行业务或重试副作用工具。

`Failed.code` 使用独立实时码段：2001 连接失败、2002 鉴权失败、2003 上游断开、2004 超时、2005 版本不兼容、2006 音频不支持、2007 Provider 内部、2008 配置无效、2009 工具结果协议错误。`message` ≤200 字符。除协议/媒体解析失败外，Provider 对会话失败发 Failed 后再发 Closed；进程可保留等待下一次 SessionOpen。

## 5. 双工、背压、打断和播放回执

主程序只保留上行媒体有界队列（默认 100 帧/2 秒，满时**丢最旧**并计数）与控制队列（默认 256）；控制帧、工具、字幕和关闭事件走控制队列，不得因媒体队列溢出而丢弃，控制队列饱和是协议/内部失败，必须关闭会话。下行待播有界队列在 Provider（默认 100 帧/2 秒，满时丢最旧并计数，计入 Closed.outputDropped）。采集回调与 Provider 播放回调只做非阻塞入队/出队，绝不让网络或设备阻塞采集、上游读取与 IPC。

上游打断事件（MOSS `response.audio.stop`/`response.interrupted` 等）到达时，Provider 立即清空本地待播、停止设备输出、使该 response/turn 的播放代次失效并拒收迟到音频帧，随后上送 `0x94 OutputInterrupted(reason="upstreamInterrupted")`。主程序收到后只作废该 response/turn 的回复与字幕状态、丢弃迟到 Caption，不执行任何播放停止动作，录音与上行推送不中断，不回送任何播放回执。`0x14 InterruptOutput` 保留：用户显式停止播放、挂断、切模式时主程序发送，Provider 映射千问 `response.cancel`（MOSS 对应上游取消语义按适配实现），并执行与上游打断相同的清本地待播、停播放、代次失效，随后上送 `0x94 OutputInterrupted(reason="explicitCancel")` 使两端状态一致。

下行播放格式与播放参考为 Provider 内部约束：下行音频解码/重采样为裸 PCM S16LE、24 kHz、单声道、20 ms、固定 960 字节后入队本地播放；播放参考与下行格式相同，必须已经实际交给设备播放，不能回送待播或已丢弃帧。MOSS 默认 client 播放，下行音频带 chunkId；Provider 本地播放模块对每个实际播完片段向其上游映射层回内部回执 `kind="chunkCompleted"`，全程不跨 IPC；`playedAudioMs` 为该片段实际交给设备播放的毫秒数（按已播样本数换算取整），标称 20 ms 仅为参考值。整段完成以「上游已宣告该 turn 音频发送完毕（`response.audio.done` 等）且本地待播队列已清空」为准，此时回 `completed`，其 chunkId=-1。收到停止时先回已播完片段，再回 `stopped`；stopped 使用当前 response/turn，chunkId 填队首未完片段 ID，无未完片段为 -1，`playedAudioMs` 仅该未完片段的实际播放时长，其他 kind 填 0。回执只确认实际播放，未播放不能伪造。千问不需要播放回执与播放参考。

## 6. 挂断、关闭、EOF 与版本错误

`hang_up` 获准时主程序立即将 session 标为失效并停止采集输入与未开始工具，随后发送 ToolResult；停止输出由 Provider 执行——Provider 在转发 function_call_output 前清空本地待播、停止播放。Provider 发送上游 function_call_output，并等待上游对该结果的接收确认：MOSS 以对应的 `conversation.item.created` 为 ACK，最多等 500 ms；千问无显式 ACK 事件，发送成功即视为确认，不等待。ACK 不是继续生成回复的理由，不发送 response.create。随后 Provider 发上游关闭；MOSS 发 `session.close` 并最多等 5 秒 `session.closed`，千问关闭 WebSocket。整个 IPC 收尾最多 6 秒；超时主程序杀进程树。物理停止或退出可直接 SessionClose，不等工具结果。

`SessionClose.reason` 为 `hangUp`/`stopped`/`modeChanged`/`shutdown`。`Closed.reason` 为 `completed`/`aborted`/`failed`/`timeout`/`shutdown`。Closed 是终帧，之后不得再发该 session 的帧。收到 SessionClose 时 Provider 停止本地播放、清空待播、释放播放设备，再走原有关闭流程。`Closed.outputDropped` 为 Provider 侧下行丢弃计数（含待播溢出与 outputEnabled=false 丢弃）。主程序结束前取消事件消费、停止采集设备、关闭 stdin 并等待最多 2 秒退出；超时杀进程树。

stdin EOF：Provider 停止本地播放、清空待播、释放播放设备，取消上行网络、停止读取，释放资源并以 0 退出；「不伪造播放回执」为 Provider 内部约束。stdout EOF：主程序将活动会话视为关闭，取消读写并回收进程。正常关闭不延长 MOSS 60 分钟等上游上限，达到上限以 Failed(2003)+Closed 结束，不能静默重连到同一 session。

`SessionOpen.protocolVersion != 1` 时 Provider 回 `Failed(code=2005,message="实时协议版本不兼容",recoverable=false)`，其中回显收到的 sessionId；随后 `Closed(reason="failed")`，不建上游连接。manifest 声明 `realtimeProtocolVersion=1`，主程序在启动前校验；不匹配直接不可用。协议版本不支持以新增未知字段的方式升级，破坏性变更提升版本。

不兼容版本的成功传输示例仍为 5 字节帧头：`type=0x10`，length 为 JSON 字节数；响应为 `type=0x97`，载荷示例：

```json
{ "sessionId": "0123456789abcdef0123456789abcdef", "code": 2005, "message": "实时协议版本不兼容", "recoverable": false }
```

紧接着是 `type=0x98`，载荷 `{ "sessionId": "0123456789abcdef0123456789abcdef", "reason": "failed", "inputDropped": 0, "outputDropped": 0 }`。缺少可解析 sessionId 时 Failed.sessionId 为 null，但 Closed 只能在已获得合法 sessionId 后发送，否则终止进程。

## 7. 正常交互

```mermaid
sequenceDiagram
    participant A as 主程序
    participant P as 实时 Provider
    participant M as 模型
    P-->>A: ProcessState(ready)
    A->>P: SessionOpen(v1, sessionId, tools)
    P->>M: 建连、附着、配置工具
    P-->>A: Ready(sessionId)
    A->>P: InputAudio / InputState(enabled)
    P->>M: 持续音频
    M-->>P: 音频、AI 文字
    P->>P: 本地待播入队并播放
    P-->>A: Caption(partial/final)
    M-->>P: function_call_arguments.done
    P-->>A: ToolCall(sessionId, responseId, callId)
    A->>P: ToolResult(原标识)
    P->>M: function_call_output
    M-->>P: 回复完成
    P-->>A: ResponseDone
    A->>P: SessionClose
    P-->>A: Closed(completed)
```

挂断时 ToolResult 后不接 ResponseDone 等待或普通续答，直接走关闭。完整状态机转移与音频回调测试必须先于实现。

## 8. 落地验收

- 所有 JSON DTO、数组根、工具描述、结果和可空字段登记到 realtime 专属 `JsonSerializerContext`；序列化必须传源生成 `JsonTypeInfo`/上下文，不使用运行时反射。每家上游 DTO 另有自己的上下文。
- 测试覆盖碎帧、跨 read 帧、长度上限、超限载荷终止通道、方向错误、未知字段/帧（含废弃号 0x92/0x16/0x17 按未知帧处置）、版本错误、EOF、PCM 格式、音频头 ID 校验、重复/迟到 ID、字幕 final 和工具参数/结果往返。
- 主程序侧测试：上行队列丢最旧、控制事件不被媒体挤掉、收到 0x94 后作废 response/turn 且迟到 Caption 丢弃、打断期间录音与上行推送持续、挂断后停止采集与资源回收、挂断 ACK 超时（主程序 6 秒超时杀进程树）；旧会话不得污染新会话。不再设主程序 PlaybackAck/PlaybackAudio 相关用例。
- Provider 侧测试（归 Provider 测试项目）：打断清空本地待播并拒收迟到帧、待播队列丢最旧计数、MOSS 片段回执三种 kind 的口径（实际播放才确认）、播放参考帧必须已实际交给设备、SessionClose/EOF 后设备释放、outputEnabled=false 丢弃计数、挂断 ACK 等待（Provider 等上游 ACK）。涉及真实播放设备与真实上游的用例标记为集成测试；Provider 播放实现完成前只能落单元测试与协议测试，不得写成已通过。
- 账号材料存在仅证明本机具备测试入口，不证明模型/音色权限、配额、单价或真实双工可用；真实调用另行标记并报告费用与结果。

## 9. 变更记录

| 日期 | 版本 | 变更 |
| --- | --- | --- |
| 2026-12-07 | 1 | 初稿：标识体系、帧类型、背压、挂断时序、EOF 与版本协商 |
| 2026-12-07 | 1 | 按架构评审 B1–B3 修订：tools 统一为对象数组；音频头校验按帧类型区分；补齐 capabilities 布尔 schema 与 Ready 示例，SessionOpen 增加 `outputEnabled`。随修订处理 S1–S7：ID 比较规则、超限载荷行为、MOSS 整段播完判定、playedAudioMs 实际口径、hang_up ACK 主体（MOSS `conversation.item.created`，千问不等待）、Ping/Pong 首版不做保活判死。版本保持 1 |
| 2026-12-08 | 1 | 播放归属移交 Provider：废弃 0x92/0x16/0x17（类型号保留不复用），capabilities 收缩为 inputAudio/outputAudio 两键，下行 PCM 退出 IPC，背压/打断/挂断执行方改写，MOSS 播放回执改 Provider 内部闭环 |
