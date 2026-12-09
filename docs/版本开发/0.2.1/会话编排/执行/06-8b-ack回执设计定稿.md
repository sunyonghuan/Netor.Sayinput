# 8b-ack 设计定稿（技术总监裁定，2026-12-09）

依据：策划 02 §1c-1（官方字段 schema，2026-12-09 补录）；05-realtime双工协议 §5（960B/20ms 帧）。
目标：MOSS Provider 按实际播放进度发送 playback.chunk.completed / playback.completed / playback.stopped，解除真实上游因缺回执阻塞后续回合的问题。

## 核心决策

1. **回执粒度 = 上游 chunk**（response.audio.context 配对的一条二进制 PCM），不是本地 960B 帧。
   一个 chunk 重采样后可能切出多个 960B 帧 + 不足一帧残余；chunk 的全部字节（含残余）实际交给 sink 后才发 chunk.completed。
2. **PlaybackQueue 泛型化** `PlaybackQueue<T>`（MOSS 侧独立改，Qwen 不动）：
   - `PlaybackFrame<T>(T Payload, long Generation)`；Enqueue(T)、TryDequeue(out PlaybackFrame<T>) 语义不变（100 帧丢最旧、代次、Reset）。
   - 新增 `InvalidateAndDrain()`：lock 内代次+1、取出全部剩余帧返回 `IReadOnlyList<PlaybackFrame<T>>`、计入 OutputDropped、清队。供打断时计算未播字节。
3. **新文件 PlaybackTracker.cs**（MOSS，internal sealed class，纯逻辑可单测，不依赖网络/WASAPI）：
   - 发送回调（由 Session 接线）：`Func<string,string,long,Task>? SendChunkCompleted`（runId,turnId,chunkId）、`Func<string,string,Task>? SendCompleted`、`Func<string,string,long,string,Task>? SendStopped`（runId,turnId,playedAudioMs,reason）。
   - `OnChunkEnqueued(runId, turnId, chunkId, int pcm24Bytes)`：登记 chunk 总字节（重采样后 24k 字节数）。
   - `OnBytesPlayed(long generation, string runId, string turnId, long chunkId, int bytes)`：仅当 generation == 当前代次才累计；某 chunk 累计 ≥ 登记字节且未回执 → 触发 SendChunkCompleted；若该 (run,turn) 已收到 audio.done 且全部 chunk 已回执 → 触发 SendCompleted。
   - `OnAudioDone(runId, turnId)`：标记发完；若此刻全部 chunk 已回执（含零 chunk）→ 立即 SendCompleted。
   - `OnInterrupted(long currentGeneration, IReadOnlyList<未播帧> drained, string reason)`：
     a. 先对「已完整播完但尚未回执」的 chunk 逐个 SendChunkCompleted（兜底）；
     b. 队首未完成 chunk 的 played_audio_ms = 已播字节 / 48（24kHz S16LE 每毫秒 48 字节），不含已确认 chunk 与未播队列；未开始为 0；
     c. SendStopped(runId, turnId, playedAudioMs, reason)。无进行中 chunk 时不发 stopped。
   - `Reset()`：清空全部登记与计数（会话重开）。
   - 线程模型：OnChunkEnqueued 在上游接收线程；OnBytesPlayed 在播放消费线程；OnInterrupted 可能在上游线程或读循环线程。全部状态一把 lock；回调在 lock 外触发（先快照再调用），避免死锁。
4. **MossUpstreamClient 新增回执发送**（新分部文件 MossUpstreamClient.Playback.cs）：
   - `SendPlaybackChunkCompletedAsync(runId, turnId, chunkId, ct)` → `{"action":"playback.chunk.completed","run_id":...,"turn_id":...,"chunk_id":<int64>}`
   - `SendPlaybackCompletedAsync(runId, turnId, ct)` → `{"action":"playback.completed","run_id":...,"turn_id":...}`
   - `SendPlaybackStoppedAsync(runId, turnId, playedAudioMs, reason, ct)` → `{"action":"playback.stopped","run_id":...,"turn_id":...,"played_audio_ms":<int64>,"reason":...}`
   - 上行键是 **action**（现有 SendJsonAsync 写 type）。裁定：主体 SendJsonAsync 增加可选参数 `string verbKey = "type"`，仅此一处最小改动，其余调用不变；新分部传 "action"。
   - chunk_id 用 WriteNumber(long)（接口参考字段表为整数；1c 实测若要求字符串再改）。
   - 发送失败吞异常落 stderr，不崩接收/播放循环。
5. **Events 分部扩展**：AudioContext 增加 UpstreamRunId/UpstreamTurnId 原始值；OnOutputAudioWithContext 签名扩为 `(pcm, localResponseId, localTurnId, chunkId, upstreamRunId, upstreamTurnId)`；OnUpstreamInterrupted 与 OnAudioDone 扩为 `(localResponseId, localTurnId, upstreamRunId, upstreamTurnId)`。回执必须用上游原始 ID。
6. **Session 接线**：
   - EnqueueOutputAudio 增加归属参数；残余缓冲按 chunk 分段登记，切 960B 帧时按段消费，帧携带归属（一帧跨两 chunk 时按字节多数归属，误差 ≤20ms，注释写明）。
   - PlaybackLoopAsync：sink.Play 成功后调 tracker.OnBytesPlayed(frame.Generation, 归属, frame.Pcm.Length)。sink 不支持/为 null 时不发回执（未实际播放不得伪造），计丢弃。
   - InterruptPlayback：改用 InvalidateAndDrain，drained 帧交 tracker.OnInterrupted；上游打断 reason="upstreamInterrupted"，0x14 显式打断 reason="explicitCancel"。
   - OnAudioDone 接 tracker.OnAudioDone；SessionOpen 时 tracker.Reset()。
   - tracker 发送回调接 _client 对应方法（_client 为 null 时不发）。
7. **测试**（MossLiveRealtime.Tests 新增 PlaybackTrackerTests.cs）：
   - chunk 全部字节播完才回执；部分播完不回执；
   - audio.done 后全部播完 → completed；done 先到、播放后完成 → completed 只发一次；
   - 打断：已播完 chunk 先回执，队首未完成 chunk played_audio_ms 正确（含 0 与部分值），未播队列不计；
   - 旧代次 OnBytesPlayed 忽略；Reset 清状态；无进行中 chunk 打断不发 stopped。
   - 泛型队列回归：现有 PlaybackQueueTests 适配 `PlaybackQueue<byte[]>`（仅类型参数改动，断言不变）。

## 边界

- Qwen 工程零改动；MOSS 主体 MossUpstreamClient.cs 仅 SendJsonAsync 加可选参数一处；RealtimeSession.cs 主文件仅加 tracker.Reset 与 OnAudioDone 接线所需最小行。
- 不 build/test/git（总监统一验证）；BCL-only、AOT、中文 XML doc、LF 无 BOM、单文件 ≤400 行。
- 不臆造 schema 外字段；played_audio_ms 用整数毫秒。