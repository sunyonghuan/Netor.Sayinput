# 7c/8c CLI 批设计定稿（技术总监，2026-12-09）

依据：策划 06（CLI 契约全文 + §5 裁定）、策划 02 §1b/§1c（官方接口）、执行 05 步骤 7c/8c。
本定稿只裁定实现细节，不改已定稿契约。官方资料本轮已重新核实（原始页面存 `.tmp/cli-research/`，不入库）：

- MOSS `GET /v1/models`（Bearer）：`{object:"list", data:[{id,object,created,owned_by}]}`，无分页。
- MOSS `GET /v1/audio/voices?limit=&after=`（Bearer）：`{object:"list", data:[{id,object:"audio.voice",name,created_at}], has_more, first_id, last_id, next_cursor}`；limit 默认 20 最大 150。
- 千问无 realtime 模型列表 API（llms.txt 全索引核实）；realtime 模型官方清单：`qwen-audio-3.1-realtime-plus` / `qwen-audio-3.1-realtime-flash` / `qwen-audio-3.0-realtime-plus` / `qwen-audio-3.0-realtime-flash`（指南「交互模式」节）。
- 千问音色（指南「音色配置」节）：3.1 系列 = `longanqian_v3.1`（默认）+ 3.1-tts-plus 4 个旗舰 + 3.1-tts-flash 88 个（去重并集 88 + longanqian = 89）；3.0 系列 = `longanqian, longanlingxin, longanlingxi, longanxiaoxin, longanlufeng` 5 个。音色仅首次 session.update 可设。
- MOSS 音色动态目录为账号级（含复刻音色），无按模型过滤参数；校验只能证明「账号可用」，模型上下文限制在 message 说明。

## 1. 批次与文件所有权（并行不写同目录）

| 批 | 负责人 | 目录（独占） | 产物 |
| --- | --- | --- | --- |
| 7c-A | 软件工程师（复用） | src/providers/Netor.Sayinput.Providers.QwenRealtime | CliSupport.cs、QwenCatalog.cs、CatalogCommands.cs、ConnectionCommands.cs、Program.cs 改分发 |
| 8c-A | 软件工程师（复用） | src/providers/Netor.Sayinput.Providers.MossLiveRealtime | CliSupport.cs、MossCatalog.cs、CatalogCommands.cs、ConnectionCommands.cs、Program.cs 改分发 |
| 7c-B | 软件工程师（复用，A 验收后） | 同上 | ConversationCommand.cs、LocalPlayback.cs/Interop 扩展、Program.cs 接 test-conversation |
| 8c-B | 软件工程师（复用，A 验收后） | 同上 | ConversationCommand.cs、LocalPlayback.cs/Interop 扩展、Program.cs 接 test-conversation |
| 7c-T / 8c-T | 测试工程师（复用，B 验收后） | src/tests/对应 Tests 工程 | CLI 黑盒用例 + 假上游 HTTP/WS 扩展 |

## 2. 通用裁定（两家同构，各自独立实现，不建共享工程）

1. **CliSupport.cs**（≤250 行）：`ReadArg(args,"--config")`；`LoadCliConfig(path)` 用 JsonDocument 读 endpoint/apiKey/model/voiceId/instructions（与 serve 的 LoadConfigAsync 同构，独立实现不动 serve 文件）；`WriteResultAsync(Stream stdout, bool ok, string message, Action<Utf8JsonWriter>? writeData)` 用 Utf8JsonWriter 手工构造单行 JSON（不新建 DTO/JsonSerializerContext，AOT 安全），经原始 stdout 流写出（Console.Out 已重定向 stderr）；`DeriveHttpBase(endpoint)`：wss→https、ws→http，取 scheme+host（丢查询串与路径），非法返回 null。
2. **退出码**（策划 06 §5 裁定 1）：0 成功；2 参数错（缺 --config/--voice-id、配置不存在/损坏/必填键缺失）；3 协议错（上游响应无法解析）；4 连接失败（DNS/TCP/WS/超时/401/403）；5 音色无效。ok 与退出码一致。
3. **脱敏**：message/data/stderr 不得出现 apiKey；HTTP 失败只报状态码不报响应体；异常统一改写为固定文案。
4. **超时**：models/voices/voice-validate 内部 15s；test-connection 内部 10s；test-conversation 内部 50s（< manifest 60s），超时自行收尾输出结果。
5. **Program.cs**：五命令从 NotImplementedCommands 占位改为真实分发；serve 路径零改动；--help 文案更新。

## 3. CatalogCommands（models / voices / voice-validate）

### Qwen（静态目录，来源标注）
- `models`：不联网。choices = 4 个 realtime 模型（3.1-plus 推荐第一，label 加「（推荐）」），当前 config.model 不在清单时补第二位（沿用 QianwenAsr.QianwenModels 语义）。data.source="static"、catalogDate="2026-12-09"。ok=true 退 0。
- `voices`：不联网。按 config.model 选目录：3.1 系列 → 89 个（longanqian_v3.1 第一 + 88 个 TTS 清单，label=中文名（性别·语言）或英文原名）；3.0 系列 → 5 个；model 缺失/未知 → 默认 3.1 目录并在 message 说明。data.source="static"、catalogDate="2026-12-09"。清单落 QwenCatalog.cs（≤400 行，89 项用紧凑数组）。
- `voice-validate`：--voice-id 优先，缺失回退 config.voiceId（策划 06 §5 裁定 3），两者皆空退 2。命中当前模型目录 → ok=true data.method="catalog"；未命中但形如 `{model}-` 前缀的复刻音色 → ok=true data.method="pattern" message 说明「复刻音色无法离线校验，以实际会话为准」；其余退 5 data.reason="not_found"。

### MOSS（动态 API）
- `models`：GET {httpBase}/v1/models（Bearer，15s）。解析 data[].id；推荐 `moss-live-1.0` 不在列表时补首位（沿用 Mosslive.RealtimeModels 实测结论：列表不含稳定 ID）；`moss-vl-realtime-` 前缀排末尾标注「（不支持实时对话）」。data.source="api"。401/403→4；网络异常→4；JSON 形态不符→3。
- `voices`：GET {httpBase}/v1/audio/voices?limit=150，has_more 时用 after=next_cursor 翻页，上限 4 页（≤600 项，choices 上限 512 截断并在 message 说明）。label=name 非空用 name 否则 id。data.source="api"。失败码同上。
- `voice-validate`：--voice-id 优先回退 config.voiceId，皆空退 2。拉取目录（同 voices 翻页）比对 id：命中 ok=true data.method="api" message 注明「已确认账号可用；模型上下文以实际会话为准」；未命中退 5 data.reason="not_found"。连接失败退 4（不降级静态，MOSS 无官方静态目录）。

## 4. ConnectionCommands（test-connection）

- 复用既有 UpstreamClient.ConnectAsync（Qwen：WS+session.created；MOSS：WS+attach_session+session_attached），成功后立即 CloseAsync+DisposeAsync。不发 session.update、不送音频、不产生推理计费（MOSS 附着即预占 3 分钟额度属平台规则，message 未提及则不写）。
- 成功：ok=true data.latencyMs=建连到确认耗时（Stopwatch）。
- 失败：InvalidOperationException/超时 → 退 4 data.stage="connect"；配置缺 apiKey/model → 退 2。

## 5. ConversationCommand（test-conversation，B 批）

1. **流程**：加载配置（endpoint/apiKey/model/voiceId 必填，缺→2）→ 建连（失败→4）→ session.update（voice/instructions，tools 空）→ 开麦（MOSS mic_state；Qwen server_vad 已配）→ 上行固定测试音频 → 等一轮回复完成 → 主动关闭 → 输出报告。
2. **测试音频**：程序内合成 1.6s 16kHz S16LE——440Hz 正弦 0.6s（幅度 8000）+ 1.0s 静音，按 100ms/3200B 实时节奏发送（Qwen Base64 append；MOSS 二进制直发）。静音尾触发 server_vad 判停。不依赖外部音频资产。
3. **完成判定**：Qwen 收 `response.done`；MOSS 收 `response.done`（或 output.transcript.done + response.audio.done 齐备）。等待上限 30s；一帧下行音频未收到且无字幕 → 退 3 data.stage="session"；连接中途断开 → 退 4 data.stage="connection"（8c 中途断线用例）。
4. **本地试播**：与 serve 共用 LocalPlayback.Create()。B 批给 IPlaybackSink 增补只读诊断成员：`string DeviceName`、`int PlaybackSampleRate`、`long PlayedFrames`（Play 成功提交后累加，Reset 不清零）、`long DroppedFrames`（缓冲不足丢弃累加）。Unsupported 实现 DeviceName=""、rate=0。设备名经 IMMDevice.OpenPropertyStore(PKEY_Device_FriendlyName) 取（Interop 增补，取不到回退 "default"）。首帧延迟：首个下行音频块到达时刻 → 首次 Play 成功时刻（Stopwatch）。
5. **报告**（策划 06 §3.2 六字段 + 会话字段）：upstreamMs=1600、downstreamMs=收到下行 PCM 折算 24k 毫秒、aiText=字幕终稿拼接截断 500 字符、events=事件名计数拍平字符串、played/playedDurationMs（PlayedFrames×1000/设备率）/deviceName/droppedFrames/firstFrameLatencyMs/playbackSampleRate。**会话完成即 ok=true**；设备问题 played=false 不误报供应商（message 说明检查输出设备）。
6. **收尾**：无论成败 CloseAsync+DisposeAsync+sink.Dispose；50s 总超时兜底输出已完成部分（ok=false 退 3 data.stage="timeout"）。

## 6. 测试（T 批，黑盒，不连真实服务）

- 参数错：五命令缺 --config → 2；voice-validate 缺值且 config 无 voiceId → 2；配置损坏 → 2。
- Qwen 静态：models/voices 退 0、source=static、choices 含推荐项；voice-validate 命中/未命中/复刻前缀三分支。
- MOSS 动态：FakeUpstreamServer 扩展 HTTP GET 应答（/v1/models、/v1/audio/voices 含翻页），config.endpoint 指 ws://127.0.0.1:port/ 推导 httpBase；models 补推荐项、voices 翻页合并、validate 命中/未命中、401→4。
- test-connection：假上游握手成功→0+latencyMs；拒绝/断开→4。
- test-conversation：假上游回字幕+音频（Qwen response.audio.delta Base64 / MOSS context+二进制）→0+六字段；无音频无字幕→3；中途断开→4。设备相关断言只验字段存在与类型（本机无设备时 played=false 合法）。
- 既有烟测 NotImplementedCommand_ReturnsExit3WithJson 需同步改为新行为（voices 缺 --config → 2）。

## 7. 边界与禁止

- 不改 serve 路径任何文件（RealtimeSession*.cs、UpstreamClient*.cs、PlaybackQueue/Tracker、FrameWriter、IdMapper）；B 批仅 LocalPlayback.cs/Interop 允许增补诊断成员（不改既有 Play/Reset 语义）。
- 不新增 NuGet；BCL-only；Utf8JsonWriter/JsonDocument，禁反射序列化；file-scoped namespace、中文 XML doc、LF 无 BOM、单文件≤400 行。
- 子智能体不 build/test/git（总监统一验证）；stdout 单行 JSON，日志 stderr。
- 真实凭据联调（1c）由总监在 CLI 落地后执行，子智能体不得接触 res/accounts.md。