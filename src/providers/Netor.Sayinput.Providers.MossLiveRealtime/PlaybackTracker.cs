using System.Runtime.CompilerServices;

// 单元测试需要访问 internal 纯逻辑类型；仅对本测试程序集开放，不放宽其他可见性。
[assembly: InternalsVisibleTo("Netor.Sayinput.Providers.MossLiveRealtime.Tests")]

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// 播放回执跟踪器（8b-ack 定稿 §3）：纯逻辑，不依赖网络 / WASAPI / 播放队列。
/// 按上游 chunk 粒度跟踪登记字节与实际已播字节，经 Session 接线的发送回调发出
/// playback.chunk.completed / playback.completed / playback.stopped。
/// 线程模型：登记在上游接收线程、已播字节在播放消费线程、打断可能在任一线程；
/// 全部状态由同一把 lock 保护，锁内按状态变更顺序登记回执，单一分发者在锁外按 FIFO 调用。
/// 回调返回的 Task 不在此等待；回调异常不吞，发送失败由调用方接线时兜底。
/// </summary>
internal sealed class PlaybackTracker
{
    internal Action<string, string>? FlushTail { get; init; }

    /// <summary>24kHz S16LE 单声道每毫秒字节数：24000 样本/秒 × 2 字节 ÷ 1000 = 48。</summary>
    private const long BytesPerMillisecond = 48;

    private readonly object _gate = new();
    private readonly Dictionary<(string RunId, string TurnId), TurnState> _turns = new();
    private readonly List<TurnState> _turnOrder = new(); // 登记顺序，供「队首未完成 chunk」查找。
    private readonly Queue<Action> _pending = new();
    private bool _dispatching;
    private long _currentGeneration;

    /// <summary>chunk 全部字节播完回执（runId, turnId, chunkId）；null 时跳过。由 Session 接线。</summary>
    public Func<string, string, long, Task>? SendChunkCompleted { get; set; }

    /// <summary>回合全部 chunk 播完且已 audio.done 的回执（runId, turnId）；null 时跳过。</summary>
    public Func<string, string, Task>? SendCompleted { get; set; }

    /// <summary>打断回执（runId, turnId, playedAudioMs, reason）；null 时跳过。</summary>
    public Func<string, string, long, string, Task>? SendStopped { get; set; }

    /// <summary>当前代次号，初始 0；仅 <see cref="AdvanceGeneration"/> 递增，<see cref="Reset"/> 不归零（代次单调）。</summary>
    public long CurrentGeneration
    {
        get
        {
            lock (_gate)
            {
                return _currentGeneration;
            }
        }
    }

    /// <summary>打断时代次加一，使旧代次在途 <see cref="OnBytesPlayed"/> 失效；由调用方在 InvalidateAndDrain 后调用。</summary>
    public void AdvanceGeneration()
    {
        lock (_gate)
        {
            _currentGeneration++;
        }
    }

    /// <summary>
    /// 登记一个上游 chunk 的重采样后 24k PCM 总字节数（上游接收线程调用）。
    /// 同 (runId, turnId, chunkId) 重复登记按字节累加（防御残余分段登记）。
    /// </summary>
    /// <param name="runId">上游原始 run_id。</param>
    /// <param name="turnId">上游原始 turn_id。</param>
    /// <param name="chunkId">上游 chunk_id。</param>
    /// <param name="pcm24Bytes">本次登记的 24kHz S16LE 字节数。</param>
    public void OnChunkEnqueued(string runId, string turnId, long chunkId, int pcm24Bytes)
    {
        lock (_gate)
        {
            var turn = GetOrAddTurn(runId, turnId);
            if (turn.ById.TryGetValue(chunkId, out var chunk))
            {
                chunk.TotalBytes += pcm24Bytes;
            }
            else
            {
                chunk = new ChunkState(chunkId, pcm24Bytes);
                turn.ById.Add(chunkId, chunk);
                turn.Chunks.Add(chunk);
            }
        }
    }

    /// <summary>
    /// 累计某 chunk 实际交给 sink 的字节数（播放消费线程调用）。
    /// 仅 generation 等于当前代次才累计；累计 ≥ 登记字节且未回执 → SendChunkCompleted（每 chunk 至多一次）；
    /// 若该 (run, turn) 已 audio.done 且全部已登记 chunk 均已回执 → SendCompleted（每回合至多一次）。
    /// </summary>
    /// <param name="generation">帧入队时的代次号。</param>
    /// <param name="runId">上游原始 run_id。</param>
    /// <param name="turnId">上游原始 turn_id。</param>
    /// <param name="chunkId">上游 chunk_id。</param>
    /// <param name="bytes">本次实际播放的字节数。</param>
    public void OnBytesPlayed(long generation, string runId, string turnId, long chunkId, int bytes)
        => OnFramePlayed(generation, runId, turnId, [(chunkId, bytes)], bytes);

    /// <summary>一次 Play 的有效前缀共用一次代次判定，全部分段记账后才派发回执。</summary>
    public void OnFramePlayed(long generation, string runId, string turnId,
        List<(long ChunkId, int Bytes)> parts, int remaining)
    {
        List<(string RunId, string TurnId, long ChunkId)>? chunkAcks = null;
        List<(string RunId, string TurnId)>? completions = null;
        lock (_gate)
        {
            if (generation == _currentGeneration && _turns.TryGetValue((runId, turnId), out var turn))
            {
                foreach (var (chunkId, bytes) in parts)
                {
                    if (remaining <= 0)
                    {
                        break;
                    }

                    int consumed = Math.Min(remaining, bytes);
                    remaining -= consumed;
                    if (!turn.ById.TryGetValue(chunkId, out var chunk))
                    {
                        continue; // 未登记部分也占用已写前缀，不能转给后续 chunk。
                    }

                    chunk.PlayedBytes += consumed;
                    if (!chunk.Acked && chunk.PlayedBytes >= chunk.TotalBytes)
                    {
                        chunk.Acked = true;
                        (chunkAcks ??= []).Add((runId, turnId, chunkId));
                    }
                }

                if (chunkAcks is not null && turn.Done && !turn.CompletedSent && AllAcked(turn))
                {
                    turn.CompletedSent = true;
                    completions = [(runId, turnId)];
                }
            }

            if (!QueueReceiptsLocked(chunkAcks, completions, stopped: null))
            {
                return;
            }
        }

        DrainReceipts();
    }

    /// <summary>
    /// 标记某 (run, turn) 上游音频已发完（audio.done）。
    /// 此刻全部已登记 chunk 均已回执（含零 chunk）→ 立即 SendCompleted。
    /// </summary>
    /// <param name="runId">上游原始 run_id。</param>
    /// <param name="turnId">上游原始 turn_id。</param>
    public void OnAudioDone(string runId, string turnId)
    {
        FlushTail?.Invoke(runId, turnId); // 在跟踪锁外排尾，避免与入队锁倒序。
        List<(string RunId, string TurnId)>? completions = null;
        lock (_gate)
        {
            var turn = GetOrAddTurn(runId, turnId);
            turn.Done = true;
            if (!turn.CompletedSent && AllAcked(turn))
            {
                turn.CompletedSent = true;
                (completions ??= new List<(string, string)>()).Add((runId, turnId));
            }

            if (!QueueReceiptsLocked(chunkAcks: null, completions, stopped: null))
            {
                return;
            }
        }

        DrainReceipts();
    }

    /// <summary>
    /// 打断结算（调用方先 InvalidateAndDrain 并 <see cref="AdvanceGeneration"/>，再把未播帧折算成归属 + 字节数传入）：
    /// a. 先兜底回执「已完整播完但尚未回执」的 chunk；
    /// b. 在 drained 中出现的 (run, turn) 里按登记顺序找队首未完成（已登记未回执）chunk，
    ///    played_audio_ms = 该 chunk 已播字节 / 48（整数除法），未播队列字节不计入；
    /// c. 发 SendStopped；无进行中 chunk 时不发 stopped。
    /// </summary>
    /// <param name="drained">被作废的未播帧折算列表（归属 + 未播字节数）；字节数不参与 ms 计算，仅用于圈定回合。</param>
    /// <param name="reason">打断原因（upstreamInterrupted / explicitCancel）。</param>
    public void OnInterrupted(IReadOnlyList<(string RunId, string TurnId, long ChunkId, int Bytes)> drained, string reason)
    {
        List<(string RunId, string TurnId, long ChunkId)>? chunkAcks = null;
        List<(string RunId, string TurnId)>? completions = null;
        (string RunId, string TurnId, long Ms, string Reason)? stopped = null;
        lock (_gate)
        {
            // a. 兜底：已播完（含零字节）但尚未回执的 chunk 逐个补发。
            foreach (var turn in _turnOrder)
            {
                foreach (var chunk in turn.Chunks)
                {
                    if (!chunk.Acked && chunk.PlayedBytes >= chunk.TotalBytes)
                    {
                        chunk.Acked = true;
                        (chunkAcks ??= new List<(string, string, long)>()).Add((turn.RunId, turn.TurnId, chunk.ChunkId));
                    }
                }

                if (turn.Done && !turn.CompletedSent && AllAcked(turn))
                {
                    turn.CompletedSent = true;
                    (completions ??= new List<(string, string)>()).Add((turn.RunId, turn.TurnId));
                }
            }

            // b. 队首未完成 chunk：仅限 drained 中出现的 (run, turn)，按登记顺序取第一个未回执者。
            var drainedTurns = new HashSet<(string, string)>();
            foreach (var frame in drained)
            {
                drainedTurns.Add((frame.RunId, frame.TurnId));
            }

            foreach (var turn in _turnOrder)
            {
                if (!drainedTurns.Contains((turn.RunId, turn.TurnId)))
                {
                    continue;
                }

                foreach (var chunk in turn.Chunks)
                {
                    if (!chunk.Acked)
                    {
                        stopped = (turn.RunId, turn.TurnId, chunk.PlayedBytes / BytesPerMillisecond, reason);
                        break;
                    }
                }

                if (stopped is not null)
                {
                    break;
                }
            }

            if (!QueueReceiptsLocked(chunkAcks, completions, stopped))
            {
                return;
            }
        }

        DrainReceipts();
    }

    /// <summary>会话重开时清空全部登记与计数；<see cref="CurrentGeneration"/> 不归零（代次单调）。</summary>
    public void Reset(long? queueGeneration = null)
    {
        lock (_gate)
        {
            _currentGeneration = queueGeneration ?? _currentGeneration;
            _turns.Clear();
            _turnOrder.Clear();
        }
    }

    /// <summary>取或建回合状态，保持登记顺序。</summary>
    private TurnState GetOrAddTurn(string runId, string turnId)
    {
        if (_turns.TryGetValue((runId, turnId), out var turn))
        {
            return turn;
        }

        turn = new TurnState(runId, turnId);
        _turns.Add((runId, turnId), turn);
        _turnOrder.Add(turn);
        return turn;
    }

    /// <summary>回合内全部已登记 chunk 是否均已回执（零 chunk 视为真）。</summary>
    private static bool AllAcked(TurnState turn)
    {
        foreach (var chunk in turn.Chunks)
        {
            if (!chunk.Acked)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>在状态锁内登记整批回执；仅空闲时由当前调用者接手分发。</summary>
    private bool QueueReceiptsLocked(
        List<(string RunId, string TurnId, long ChunkId)>? chunkAcks,
        List<(string RunId, string TurnId)>? completions,
        (string RunId, string TurnId, long Ms, string Reason)? stopped)
    {
        if (chunkAcks is not null && SendChunkCompleted is { } sendChunk)
        {
            foreach (var ack in chunkAcks)
            {
                _pending.Enqueue(() => sendChunk(ack.RunId, ack.TurnId, ack.ChunkId));
            }
        }

        if (completions is not null && SendCompleted is { } sendCompleted)
        {
            foreach (var completion in completions)
            {
                _pending.Enqueue(() => sendCompleted(completion.RunId, completion.TurnId));
            }
        }

        if (stopped is { } stop && SendStopped is { } sendStopped)
        {
            _pending.Enqueue(() => sendStopped(stop.RunId, stop.TurnId, stop.Ms, stop.Reason));
        }

        if (_dispatching || _pending.Count == 0)
        {
            return false;
        }

        _dispatching = true;
        return true;
    }

    /// <summary>并发和重入只追加。同步异常延迟到排空后向分发者抛出。</summary>
    private void DrainReceipts()
    {
        List<Exception>? errors = null;
        while (true)
        {
            Action publish;
            lock (_gate)
            {
                // 判空与交还分发权必须原子完成，避免新回执无人处理。
                if (!_pending.TryDequeue(out publish!))
                {
                    _dispatching = false;
                    break;
                }
            }

            try
            {
                publish();
            }
            catch (Exception ex)
            {
                (errors ??= []).Add(ex);
            }
        }

        if (errors is [var single])
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(single);
        }
        if (errors is not null)
        {
            throw new AggregateException(errors);
        }
    }

    /// <summary>单个上游 chunk 的登记与播放计数。</summary>
    private sealed class ChunkState(long chunkId, long totalBytes)
    {
        /// <summary>上游 chunk_id。</summary>
        public long ChunkId { get; } = chunkId;

        /// <summary>登记的 24k PCM 总字节数（重复登记累加）。</summary>
        public long TotalBytes { get; set; } = totalBytes;

        /// <summary>累计实际已播字节数。</summary>
        public long PlayedBytes { get; set; }

        /// <summary>是否已发 chunk.completed（每 chunk 至多一次）。</summary>
        public bool Acked { get; set; }
    }

    /// <summary>单个 (run, turn) 回合的 chunk 集合与 done / completed 状态。</summary>
    private sealed class TurnState(string runId, string turnId)
    {
        /// <summary>上游原始 run_id。</summary>
        public string RunId { get; } = runId;

        /// <summary>上游原始 turn_id。</summary>
        public string TurnId { get; } = turnId;

        /// <summary>是否已收到 audio.done。</summary>
        public bool Done { get; set; }

        /// <summary>是否已发 playback.completed（每回合至多一次）。</summary>
        public bool CompletedSent { get; set; }

        /// <summary>按登记顺序的 chunk 列表。</summary>
        public List<ChunkState> Chunks { get; } = new();

        /// <summary>按 chunk_id 查找。</summary>
        public Dictionary<long, ChunkState> ById { get; } = new();
    }
}