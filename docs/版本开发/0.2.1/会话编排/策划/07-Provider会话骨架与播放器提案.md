# Provider 会话骨架与播放器提案（步骤 7/8 前置设计）

（分批编写，本批第 1 节；播放方案细节与待裁定项由下一批补充。）

- 适用工程：`MossLiveRealtime`（步骤 7）与 `QwenRealtime`（步骤 8），两家各自项目内同构实现，**不建共享工程**。
- 既有基线（已核实）：两家 Program 六命令占位已建；realtime 协议 6 文件经 Compile Link 共享；BCL-only、AOT、单文件 ≤400 行。
- 既有参照（旧工程，只读不改）：`Mosslive/MossSession.cs`（stdin 读循环）、`MossLiveClient.cs` + `.Events.cs`（ClientWebSocket）、`MossFrameWriter.cs`（stdout 帧写出）。
- 协议 v1 关键约束（本清单的设计前提）：stdin 帧 = 1 字节类型 + 4 字节小端长度，未知帧跳过、连续 100 判错；`ProcessState(warming→ready)` → `SessionOpen(v1 校验)` → 上游建连（≤5s）→ `Ready(capabilities 两键)`；`InputAudio` 48+640 持续上送；下行音频 Provider 本地播放（24kHz S16LE、20ms、960B/帧，待播 100 帧丢最旧）；打断 = 清队 + 代次失效 + `0x94` 上送；MOSS 48k→24k 重采样 + `chunkCompleted` 内部回执；挂断 ACK MOSS ≤500ms、千问发送即确认；`Closed` 终帧含 `inputDropped/outputDropped`；stdin EOF 释放设备退 0。

## 1. serve 会话骨架文件清单

两家项目内文件名与职责同构（上游类名带各自前缀），行数均为预估上限，硬约束单文件 ≤400 行。

| 文件名 | 职责一句话 | 预估行数 |
| --- | --- | --- |
| `RealtimeSession.cs` | stdin 读循环 + 会话状态机（warming→ready→open→closed）+ 帧分发 + 打断编排 + Closed 收尾与计数汇总 | ~350 |
| `RealtimeFrameWriter.cs` | stdout 帧写出（类型 + 小端长度 + 载荷）+ 每帧 flush，参照旧 `MossFrameWriter.cs` | ~120 |
| `MossUpstreamClient.cs` / `QwenUpstreamClient.cs` | ClientWebSocket 鉴权建连（≤5s 超时）+ session 配置下发 + 上行音频/打断/挂断发送 | ~250 |
| `MossUpstreamClient.Events.cs` / `QwenUpstreamClient.Events.cs` | 上游事件解析与映射 partial：Caption/ToolCall/下行音频/挂断 ACK 转内部事件 | ~300 |
| `RealtimeIdMapper.cs` | r/t 固定宽度零填充 ID 生成 + 上游 ID 双向映射 + callId 原样保留，纯逻辑便于单测 | ~120 |
| `PlaybackQueue.cs` | 有界待播队列（100 帧丢最旧）+ OutputGeneration 代次管理 + inputDropped/outputDropped 计数 | ~150 |
| `LocalPlayback.cs` | `IPlaybackSink` 抽象 + Windows WASAPI render 实现 + 其他平台 notSupported 降级 | ~250 |
| `UpstreamAudioDecoder.cs`（仅 MOSS） | base64 PCM 解码 + 48k→24k 重采样 + chunkCompleted 内部回执触发 | ~180 |

合并与取舍说明：

1. **千问侧不建 `UpstreamAudioDecoder.cs`**：千问下行已是 24kHz，解码仅剩 base64→PCM 约 40 行，无独立复用与单测价值，并入 `QwenUpstreamClient.Events.cs`；MOSS 侧保留独立文件，因重采样算法需要独立单元测试且行数可观。
2. **`RealtimeFrameWriter.cs` 视共享协议现状取舍**：若 Compile Link 的 realtime 协议 6 文件已含帧写出实现，则直接复用、不新建此文件（落地时以协议文件实际内容为准，本清单按「需新建」预估）。
3. **`RealtimeIdMapper.cs` 不并入 Session**：ID 生成与映射是纯函数逻辑，独立文件可直接单测固定宽度零填充与 callId 保留规则，避免 Session 逼近 400 行上限。
4. **`PlaybackQueue.cs` 与 `LocalPlayback.cs` 不合并**：队列/代次/丢帧计数是平台无关纯逻辑（可单测），WASAPI 是平台相关资源管理（需实测），边界清晰且合并后超 400 行风险高。
5. **打断逻辑归 Session 不归 Queue**：清队 + 代次失效 + `0x94` 上送是跨模块编排，由 `RealtimeSession.cs` 调用 Queue 与 UpstreamClient 完成，Queue 只提供清队与代次原语。

组件图（两家同构，Upstream 按各家替换）：

```mermaid
flowchart LR
    subgraph Host["主进程（speechs 宿主）"]
        STDIN[stdin 帧流]
        STDOUT[stdout 帧流]
    end
    subgraph Provider["Provider serve 进程（MossLiveRealtime / QwenRealtime）"]
        SESSION["RealtimeSession<br/>读循环+状态机+帧分发"]
        WRITER["RealtimeFrameWriter<br/>帧写出+flush"]
        IDMAP["RealtimeIdMapper<br/>r/t 生成+ID 映射"]
        UPSTREAM["Moss/QwenUpstreamClient<br/>(+.Events.cs 解析映射)"]
        DECODER["UpstreamAudioDecoder<br/>(仅 MOSS：重采样)"]
        QUEUE["PlaybackQueue<br/>100 帧有界+代次+计数"]
        PLAYBACK["LocalPlayback<br/>WASAPI / notSupported"]
    end
    CLOUD["上游实时服务<br/>(WebSocket)"]

    STDIN -->|"ProcessState/SessionOpen/InputAudio/打断/挂断"| SESSION
    SESSION -->|"InputAudio 48+640 / 0x94 / 挂断"| UPSTREAM
    SESSION <--> IDMAP
    UPSTREAM <-->|"鉴权建连≤5s / 上行 / 下行事件"| CLOUD
    UPSTREAM -->|"Caption/ToolCall/Ready/ACK"| SESSION
    UPSTREAM -->|"下行音频 base64 PCM"| DECODER
    DECODER -->|"24kHz S16LE 960B/20ms"| QUEUE
    QUEUE --> PLAYBACK
    SESSION -->|"ProcessState/Ready/Caption/ToolCall/Closed"| WRITER
    WRITER --> STDOUT
    SESSION -.->|"打断：清队+代次失效"| QUEUE
```

说明：千问侧无 DECODER 节点，下行音频经 `.Events.cs` 内 base64 解码后直接入 QUEUE。

## 2. 分批实施建议

原则：每批落盘 1–3 个新文件；两家目录不同，7 系与 8 系可并行；每批完成即验证，不带病进入下一批。7a/8a 范围涉及 5 个文件，拆为两次落盘（a-1 / a-2），仍属同一验收批。

### 批次 7a / 8a：serve 骨架 + 鉴权建连 + 上送 + Caption 映射（不含播放）

下行音频本批**先丢弃并计数**（累计进 `outputDropped`，由 Closed 终帧带出），播放留待 b 批。

| 落盘 | 文件 | 内容 |
| --- | --- | --- |
| 7a-1 / 8a-1 | `RealtimeSession.cs`、`RealtimeFrameWriter.cs`（若共享协议已含写出则省）、`RealtimeIdMapper.cs` | 读循环、状态机、帧分发、帧写出、ID 生成与映射 |
| 7a-2 / 8a-2 | `MossUpstreamClient.cs` + `.Events.cs` / `QwenUpstreamClient.cs` + `.Events.cs` | 鉴权建连、session 配置、InputAudio 上送、Caption/ToolCall 映射 |

验收要点：

- a-1（帧层单测，不依赖上游）：1 字节类型 + 4 字节小端长度解析正确；未知帧跳过、连续 100 判错退出；`ProcessState(warming→ready)` 时序正确；`SessionOpen` v1 校验拒绝非法版本；r/t 固定宽度零填充与 callId 保留单测通过；stdin EOF 退 0。
- a-2（对真实上游联调）：建连 ≤5s，超时走错误终帧；`Ready` capabilities 两键齐全；`InputAudio` 48+640 持续上送不阻塞读循环；Caption/ToolCall 经 ID 映射后正确写出 stdout；下行音频丢弃计数准确；stdin EOF 释放连接与设备后退 0。

### 批次 7b / 8b：播放器 + 待播队列 + 打断 + MOSS 回执

| 落盘 | 文件 | 内容 |
| --- | --- | --- |
| 7b / 8b | `PlaybackQueue.cs`、`LocalPlayback.cs`、`UpstreamAudioDecoder.cs`（仅 MOSS，千问侧本批 2 文件） | 有界队列与代次、WASAPI 播放与降级、MOSS 重采样与内部回执 |

验收要点：

- 播放格式 24kHz S16LE、20ms、960B/帧；待播满 100 帧丢最旧且 `outputDropped` 计数递增。
- 打断：清队 + OutputGeneration 代次失效（旧代次帧不再出声）+ `0x94` 上送，三者时序一致；队列/代次逻辑单测覆盖。
- MOSS：48k→24k 重采样正确性单测；`chunkCompleted` 仅内部回执不外发；挂断 ACK ≤500ms。千问：挂断发送即确认。
- `Closed` 终帧 `inputDropped/outputDropped` 与实际丢弃一致；非 Windows 平台 notSupported 降级路径可走通（不崩溃、有明确状态上报）；EOF 释放音频设备退 0。

### 批次 7c / 8c：CLI 四命令

| 落盘 | 文件 | 内容 |
| --- | --- | --- |
| 7c / 8c | `Program.cs`（改既有占位为实现，非新建）；如单文件超 400 行则拆出 `CliCommands.cs` | 四命令按既有 Program 占位命令集实现，经 stdin/stdout 帧协议与 serve 交互 |

验收要点：

- 四命令与 serve 的帧交换逐一实测（命令集以 Program 既有六命令占位中划归 CLI 的四条为准，落地前核对）；错误路径有明确错误帧与退出码；serve 未启动/中途退出时 CLI 不悬挂；AOT 发布产物上验证通过。

### 并行与依赖

- 依赖链：a-1 → a-2 → b → c（同家内串行）；7 系与 8 系全程可并行（不同目录，无共享新文件）。
- 共享 realtime 协议 6 文件本提案不改；若 b/c 批发现协议缺口，先回到协议文件评审再动，不在单家内私改。
- 共享 realtime 协议 6 文件本提案不改；若 b/c 批发现协议缺口，先回到协议文件评审再动，不在单家内私改。

## 3. 播放方案与技术裁定（技术总监，2026-12-08，替代原待裁定批）

1. **编号纠正**：执行清单步骤 7=千问（QwenRealtime）、步骤 8=MOSS（MossLiveRealtime）；本提案 §2 的 7 系/8 系批次号按此对调理解（批次内容不变，两家仍全程并行）。
2. **Windows 播放自研 WASAPI render P/Invoke**：不新增 NuGet；参照 Infrastructure/Audio/WasapiInterop.cs 的 capture 侧 COM 声明写法（只读参考，不链接不复制其 capture 逻辑）；IAudioClient 共享模式 + IAudioRenderClient，事件驱动或轮询均可，推荐轮询（与既有 capture 风格一致，避免 COM 回调线程复杂度）；设备缓冲取默认周期，20ms 帧节奏由队列消费线程控制。
3. **重采样不链接 Infrastructure/Audio 文件**（零迁移裁定仅覆盖 Realtime 6 文件）：MOSS 48k→24k 为整数 2:1 抽取，在 UpstreamAudioDecoder.cs 内自写精简线性插值/均值抽取（约 30 行）+独立单测，不复制 AudioResampler.cs 全文。
4. **非 Windows 平台本轮 notSupported 降级**：LocalPlayback 在非 Windows 返回 played=false 与明确状态，不阻塞会话；macOS/Linux 播放实现归步骤 10 平台批（需实机验证环境）。
5. **CLI 不通过帧协议与 serve 交互**（纠正 §2 批次 7c/8c 描述）：按策划 06 §2，CLI 命令是独立进程直连上游（--config 读配置），不读 stdin；test-conversation 与 serve 共用同一 LocalPlayback/PlaybackQueue 实现（同进程内复用类，非跨进程）。
6. **RealtimeFrameWriter 新建**：已核实共享 6 文件只含解析（TryReadHeader/TryParseAudioFrame）不含写出；参照旧 MossFrameWriter 新建。
7. **a-2 验收口径**：真实上游联调归 1c 实测项（需账号权限）；本轮 a-2 验收用本地假上游 WebSocket（测试内自建 HttpListener/WebSocket 或注入抽象）验证协议映射，真实连接状态单列未执行。
8. **上游事件 DTO**：各家独立 JsonSerializerContext（AOT 源生成），不复用 realtime IPC 的 RealtimeJsonContext；上游字段依据策划 02 官方摘录，不臆造。