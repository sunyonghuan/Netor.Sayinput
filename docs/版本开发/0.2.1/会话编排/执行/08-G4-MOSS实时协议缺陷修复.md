# G-4 MOSS 实时协议缺陷修复（执行步骤）

- 版本：0.2.1
- 功能：会话编排
- 建立日期：2026-12-12
- 负责人：技术总监（方案与验收）、软件工程师（实现）

## 1. 背景

0.2.1 验收遗留 G-4：MOSS `test-conversation` 真实连接 30 秒内无下行音频与字幕，退出码 3，events 停在 `response.audio.started`。

G-4 原判定「CLI 未上行测试音频」，已由软件工程师补上行音频（`ConversationCommand.RunSessionAsync` 增加 16 帧 × 3200 B / 100 ms 上行），但真实复测仍失败且现象不变。技术总监据此重新做根因隔离。

## 2. 根因（受控实验结论）

技术总监以纯 BCL WebSocket 探针做多组受控真实连接，逐步收敛：

| 实验 | 变量 | 结果 | 证据 |
| --- | --- | --- | --- |
| 变体 B 显式 `attach_session` | 复刻 CLI 附着方式 | 成功，622080 B，`response.ended` | `.tmp/cli-1c/probe-attach-out.txt` |
| 变体 C 并发接收 + 顺序发送 | 复刻 CLI 收发时序 | 成功，675840 B，`response.ended` | `.tmp/cli-1c/probe-concurrent-out.txt` |
| 变体 E 复刻 CLI 协议 + 数字 `chunk_id` 回执 | 复刻 CLI 回执形态 | 收到 context 1–20 后连收 20 个 `error: invalid_public_request`，随后 `response.audio.stop` / `response.interrupted` reason=`playback_timeout` | `.tmp/cli-1c/probe-exact-out.txt` |

结论：`attach_session`、并发接收、`session.update` 顺序均不是根因。技术总监继而在真实 CLI 路径临时插入诊断日志（已还原）抓到崩溃栈：

```text
[recv-unexpected] InvalidOperationException: JsonElementHasWrongType, Number, String
   at System.Text.Json.JsonDocument.TryGetValue(Int32 index, Int64& value)
   at MossUpstreamClient.MapAudioContext(...) MossUpstreamClient.Events.cs:line 145
   at MossUpstreamClient.HandleTextMessage(...)
   at MossUpstreamClient.ReceiveLoopAsync(...)
```

由此确认三个缺陷：

1. **解析缺陷（决定性）**：`MapAudioContext` 对字符串型 `chunk_id` 调用 `JsonElement.TryGetInt64()`。该方法在 `ValueKind` 为 `String` 时**抛 `InvalidOperationException`**，不是返回 false。MOSS 实测 `chunk_id` 为字符串（`"1"`…`"80"`），故首个 `response.audio.context` 即崩死接收循环，后续 context、二进制音频、字幕、终态全部丢失。
2. **回执形态缺陷**：`SendPlaybackChunkCompletedAsync` 用 `WriteNumber` 发 `chunk_id` 数字。官方 §1c-1 规定 `chunk_id` 为 string（与 context 返回形态一致），数字形态被 MOSS 判 `invalid_public_request`，`delivery_lead_ms` 额度耗尽后触发 `playback_timeout`。
3. **静默死亡缺陷**：`ReceiveLoopAsync` 仅捕获 `OperationCanceledException` / `WebSocketException`，其他异常使接收循环静默终止且不触发 `OnDisconnected`，上层只能等满 30 秒超时，掩盖真实原因。

## 3. 方案必答项

| 必答项 | 结论 |
| --- | --- |
| 改动落在哪些模块、文件、契约 | 仅 `src/providers/Netor.Sayinput.Providers.MossLiveRealtime/` 内 4 个文件；均为 Provider 内部实现，不触碰 Domain/Application 契约、不触碰 realtime 双工协议帧定义 |
| 是否触碰项目硬约束 | 否。仍为 `speechs/` 子进程接入；主进程无供应商协议；无 WebView2 / GIF；不新增依赖；Native AOT 兼容（不用反射、不用动态序列化） |
| 数据结构、配置、依赖是否变更 | 均不变。不新增类型、不改 manifest、不改配置 schema |
| 失败路径与降级 | 解析失败仍按「上下文不完整」丢弃计数；回执发送失败仍吞异常落 stderr；接收循环异常改为上报断连，上层立即判定而非等 30 秒 |
| 如何验证 | 软件工程师：`dotnet build` + `dotnet test`（MossLiveRealtime.Tests，含新增字符串 chunk_id 回归用例）；技术总监：清理残留进程后单次真实 `test-conversation`，核对 `ok`、`downstreamMs>0`、`aiText` 非空、events 含 `response.audio.context` / `output.transcript.done` |

## 4. 执行步骤

### 步骤 1：修正 `MapAudioContext` 的 `chunk_id` 解析

- 负责人：软件工程师
- 前置：无
- 操作：`MossUpstreamClient.Events.cs` 中 `MapAudioContext`，把
  `!chunk.TryGetInt64(out var chunkId) && !(chunk.ValueKind == String && long.TryParse(...))`
  改为**先按 `ValueKind` 分支**：`Number` 用 `TryGetInt64`；`String` 用 `long.TryParse(chunk.GetString(), ...)`；其他类型直接判为不完整。任一失败按现有语义置 `_pendingAudioContext = null` 并返回。
- 产出：修改后的 `MapAudioContext`（不改变方法签名与其余逻辑）
- 完成条件：字符串与整数两种 `chunk_id` 均解析成功；非数字字符串与非数字/字符串类型不抛异常且按不完整丢弃

### 步骤 2：回执 `chunk_id` 改为字符串

- 负责人：软件工程师
- 前置：步骤 1
- 操作：`MossUpstreamClient.Playback.cs` 中 `SendPlaybackChunkCompletedAsync`，`writer.WriteNumber("chunk_id", chunkId)` 改为 `writer.WriteString("chunk_id", chunkId.ToString(CultureInfo.InvariantCulture))`。保持方法签名 `long chunkId` 不变，不引入区域文化依赖。
- 产出：修改后的 `SendPlaybackChunkCompletedAsync`
- 完成条件：回执 JSON 中 `chunk_id` 为字符串；`dotnet build` 零警告零错误

### 步骤 3：修正 `SessionState.ReadAudioContext` 同源缺陷

- 负责人：软件工程师
- 前置：步骤 1
- 操作：`ConversationCommand.cs` 中 `SessionState.ReadAudioContext`，`chunk.TryGetInt64(out _contextChunkId) && (String && long.TryParse(...))` 的等价写法存在**同一 `TryGetInt64` 误用**，按步骤 1 的 `ValueKind` 分支方式修正；失败时维持现有「清空上下文」语义。
- 产出：修改后的 `ReadAudioContext`
- 完成条件：字符串与整数 `chunk_id` 均解析成功且不抛异常

### 步骤 4：接收循环异常上报断连

- 负责人：软件工程师
- 前置：步骤 1–3
- 操作：`MossUpstreamClient.cs` 中 `ReceiveLoopAsync`，在现有两个 catch 之后追加一个 `catch (Exception)`，执行 `FailPending(...)` 与 `OnDisconnected?.Invoke(...)`（原因文案不含报文与凭据）。不得改变 `OperationCanceledException`（Dispose 路径，不回调断连）与 `WebSocketException` 既有语义。
- 产出：修改后的 `ReceiveLoopAsync`
- 完成条件：接收循环遇未预期异常时上层立即收到断连，不再静默等超时

### 步骤 5：补字符串 `chunk_id` 回归测试

- 负责人：软件工程师
- 前置：步骤 1–3
- 操作：在 `src/tests/Netor.Sayinput.Providers.MossLiveRealtime.Tests/` 内，用既有 `FakeUpstreamServer` 增加用例：上游下发 `response.audio.context` 且 `chunk_id` 为字符串时，本地不抛异常、音频上下文被正确配对（可由 `OnOutputAudioWithContext` 或等价可观测出口断言）。用例须能在修复前失败、修复后通过。若既有测试骨架无法观测该出口，改用可断言的最小替代出口并在交付说明中写明。
- 产出：新增测试用例 + `dotnet test` 输出
- 完成条件：新增用例通过；`dotnet test` 全部通过且无跳过新增项

### 步骤 6：技术总监真实复测与验收

- 负责人：技术总监
- 前置：步骤 1–5 交付
- 操作：清理残留 `MossLiveRealtime` 进程 → 独立构建 → 独立跑 MossLiveRealtime.Tests → 单次真实 `test-conversation` → 读取输出核对判据
- 产出：验收结论与记录落盘
- 完成条件：见第 5 节判据

## 5. 验收判据

| 项 | 判据 |
| --- | --- |
| 构建 | `dotnet build` 零警告零错误 |
| 单元测试 | `dotnet test` MossLiveRealtime.Tests 全通过，新增用例覆盖字符串 `chunk_id` |
| 真实连接 | `ok=true`；`downstreamMs>0`；`aiText` 非空；`events` 含 `response.audio.context` 与 `output.transcript.done`；无 `invalid_public_request`；无 `playback_timeout` |
| 边界 | 无 `chunk_id` 类型误用残留；接收循环异常不再静默 |

## 6. 约束

- 只允许修改：`MossUpstreamClient.Events.cs`、`MossUpstreamClient.Playback.cs`、`MossUpstreamClient.cs`、`ConversationCommand.cs`，以及 `MossLiveRealtime.Tests` 内新增/修改测试文件。
- 禁止修改：`manifest.json`、`Program.cs`、其他 Provider、Domain/Application/Infrastructure 任何文件、`RealtimeFrameWriter` 与帧定义。
- 禁止新增 NuGet 依赖、禁止新增工程。
- 禁止执行真实连接与 `test-conversation`（由技术总监复测，避免重复计费）。
- 不得把 `.tmp/cli-1c/moss.json` 中的 apiKey 写入代码、日志、注释或交付说明。
- 交付须附：改动文件与行号、`dotnet build` 与 `dotnet test` 的真实输出摘要。

## 7. 状态

| 步骤 | 状态 |
| --- | --- |
| 1 修正 MapAudioContext | 已完成 |
| 2 回执 chunk_id 字符串化 | 已完成（含 XML 注释同步） |
| 3 修正 ReadAudioContext | 已完成 |
| 4 接收循环异常上报 | 已完成 |
| 5 字符串 chunk_id 回归测试 | 已完成（`StringChunkId_AudioContext_KeepsReceiveLoopAlive`，含回环验证） |
| 6 技术总监真实复测验收 | 已完成，通过（ok=true、downstreamMs=6240、aiText 非空、context×63、response.ended） |

执行记录：`docs/版本开发/0.2.1/会话编排/记录/2026-12-12-G4-MOSS实时协议缺陷修复.md`。