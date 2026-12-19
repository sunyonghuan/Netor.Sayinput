namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>待播帧负载：960B/20ms 定长 PCM 与上游归属（回执须用上游原始 ID，定稿 06 §6）。</summary>
internal sealed class PlaybackItem(string runId, string turnId)
{
    public byte[] Pcm { get; } = new byte[960];
    public string RunId { get; } = runId;
    public string TurnId { get; } = turnId;
    public int ValidBytes { get; private set; }
    public List<(long ChunkId, int Bytes)> Parts { get; } = [];

    public int Append(ReadOnlySpan<byte> pcm, long chunkId)
    {
        int count = Math.Min(pcm.Length, Pcm.Length - ValidBytes);
        pcm[..count].CopyTo(Pcm.AsSpan(ValidBytes));
        Parts.Add((chunkId, count));
        ValidBytes += count;
        return count;
    }
}

/// <summary>
/// RealtimeSession 本地播放分部（7b 批 + 8b-ack-D 接线）：播放 sink 接线、待播队列消费循环、
/// 输出入队 / 打断 / 收尾。上游回调把 PCM 按 chunk 归属拷贝入队，消费线程出队送 sink，
/// 播放成功后经 <see cref="PlaybackTracker"/> 按实际进度发播放回执；
/// 打断 = 清残余 + 代次失效取出未播帧结算 stopped + 设备缓冲清空。
/// 下行 PCM 重新分帧为 960B/20ms 定长帧后入队（协议 §5）。
/// </summary>
internal sealed partial class RealtimeSession
{
    /// <summary>有界待播队列：容量上限 + 代次失效 + 丢弃计数，消费线程与回调线程并发访问。</summary>
    private readonly PlaybackQueue<PlaybackItem> _playbackQueue = new();

    /// <summary>播放回执跟踪器（8b-ack-D）：按上游 chunk 粒度登记 / 累计已播字节，发送回调在 OpenUpstreamAsync 接线。</summary>
    private readonly PlaybackTracker _playbackTracker;

    /// <summary>本地播放 sink；null 表示尚未启动播放（<see cref="StartPlayback"/> 惰性创建）。</summary>
    private IPlaybackSink? _sink;

    /// <summary>播放消费循环的取消源；随 <see cref="StopPlaybackAsync"/> 取消并置 null。</summary>
    private CancellationTokenSource? _playbackCts;

    /// <summary>播放消费循环任务；null 表示循环未启动或已收尾。</summary>
    private Task? _playbackTask;

    /// <summary>队空时阻塞消费循环；有帧入队或停止播放时 Release 唤醒，避免 10ms 轮询。</summary>
    private SemaphoreSlim _playbackSignal = new(0);

    /// <summary>输出播放总开关；false 时下行音频计数丢弃（预留静音 / 降级配置用）。</summary>
    private bool _outputEnabled = true;

    // 每轮最多暂存一帧，入队后不再修改。打断与补尾串行，避免旧尾进入新代次。
    private readonly object _tailGate = new();
    private readonly Dictionary<(string RunId, string TurnId), PlaybackItem> _tails = [];

    private void ResetPlayback()
    {
        lock (_tailGate)
        {
            _tails.Clear();
            _playbackQueue.Reset();
            _playbackTracker.Reset(_playbackQueue.CurrentGeneration);
        }
    }

    private void FlushTail(string runId, string turnId)
    {
        lock (_tailGate)
        {
            if (_tails.Remove((runId, turnId), out var tail))
            {
                _playbackQueue.Enqueue(tail); // 新数组未写入的后缀已为零。
                _playbackSignal.Release();
            }
        }
    }

    /// <summary>
    /// 启动本地播放：惰性创建 sink（<see cref="LocalPlayback.Create"/>）并拉起消费循环。
    /// 幂等：sink 与循环均已存在时不重复创建。
    /// </summary>
    private void StartPlayback()
    {
        _sink ??= LocalPlayback.Create();
        if (_playbackTask is null)
        {
            _playbackCts = new CancellationTokenSource();
            _playbackTask = Task.Factory.StartNew(
                () => PlaybackLoopAsync(_playbackCts.Token),
                CancellationToken.None,
                TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
                TaskScheduler.Default).Unwrap();
        }
    }

    /// <summary>
    /// 播放消费循环：队里有数据时连续写入设备（每轮最多 25 帧）；队空时用信号量等待唤醒。
    /// sink.Play 返回实际写入字节后按帧归属累计（回执由 tracker 判定）；未写入则计丢弃且不发回执；
    /// sink 为 null 或不支持时帧已出队，只计丢弃不发回执（未实际播放不得伪造），且不计入本轮写入帧数。
    /// 取消（<see cref="OperationCanceledException"/>）为正常收尾，不向外抛。
    /// </summary>
    private async Task PlaybackLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var writtenFrames = 0;
                while (writtenFrames < 25 && _playbackQueue.TryDequeue(out var frame))
                {
                    var item = frame.Payload;
                    var sink = _sink;
                    if (sink is null || !sink.IsSupported)
                    {
                        _outputDropped++; // 帧已取出但无处可播：计丢弃，不发回执。
                        continue;
                    }

                    var written = sink.Play(item.Pcm);
                    int remaining = Math.Clamp(written, 0, item.ValidBytes);
                    if (remaining < item.ValidBytes)
                    {
                        _outputDropped++; // 短写的后缀未交付，不用后续帧或补零抵账。
                    }

                    _playbackTracker.OnFramePlayed(frame.Generation, item.RunId, item.TurnId, item.Parts, remaining);
                    writtenFrames++;
                }

                if (writtenFrames == 0)
                {
                    await _playbackSignal.WaitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    await Task.Delay(20, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 收尾取消：正常返回。
        }
    }

    /// <summary>
    /// 下行音频入队（上游回调线程调用）：先按上游归属登记 chunk 总字节（pcm 已是 24k 重采样后字节）；
    /// 输出关闭、sink 未启动或不支持时计数丢弃（登记后无播放进度，不会伪造回执）；
    /// 否则按 chunk 分段累积进残余缓冲并切 960B（24kHz S16LE 20ms）定长帧入队（协议 §5），
    /// 不足一帧的尾部留在 <c>_tails</c> 等待下一块。
    /// </summary>
    private void EnqueueOutputAudio(ReadOnlyMemory<byte> pcm, string runId, string turnId, long chunkId)
    {
        lock (_tailGate)
        {
            _playbackTracker.OnChunkEnqueued(runId, turnId, chunkId, pcm.Length);
            if (!_outputEnabled || _sink is null || !_sink.IsSupported)
            {
                _outputDropped++;
                return;
            }

            var key = (runId, turnId);
            _tails.Remove(key, out var item);
            while (!pcm.IsEmpty)
            {
                item ??= new PlaybackItem(runId, turnId);
                int copied = item.Append(pcm.Span, chunkId);
                pcm = pcm[copied..];
                if (item.ValidBytes == item.Pcm.Length)
                {
                    _playbackQueue.Enqueue(item);
                    _playbackSignal.Release();
                    item = null;
                }
            }

            if (item is not null)
            {
                _tails.Add(key, item);
            }
        }
    }

    /// <summary>
    /// 打断播放：清残余 + 代次失效并取出未播帧折算归属交 tracker 结算
    /// （兜底 chunk 回执 + 队首未完成 chunk 的 playback.stopped）+ 清空设备待播缓冲。
    /// </summary>
    /// <param name="reason">打断原因（upstreamInterrupted / explicitCancel），透传 playback.stopped。</param>
    private void InterruptPlayback(string reason)
    {
        IReadOnlyList<PlaybackFrame<PlaybackItem>> drainedFrames;
        lock (_tailGate)
        {
            _tails.Clear();
            drainedFrames = _playbackQueue.InvalidateAndDrain();
            _playbackTracker.AdvanceGeneration();
        }
        var drained = new List<(string RunId, string TurnId, long ChunkId, int Bytes)>(drainedFrames.Count);
        foreach (var frame in drainedFrames)
        {
            var item = frame.Payload;
            foreach (var (chunkId, bytes) in item.Parts)
            {
                drained.Add((item.RunId, item.TurnId, chunkId, bytes));
            }
        }

        _playbackTracker.OnInterrupted(drained, reason);
        _sink?.Reset();
    }

    /// <summary>
    /// 停止播放并释放资源（SessionClose / EOF / 断连收尾用，幂等）：
    /// 取消并等待消费循环退出（吞取消异常），代次失效清队，释放 sink。
    /// 收尾不发回执（会话已结束），故保留 <see cref="PlaybackQueue{T}.Invalidate"/> 不走 drained 结算。
    /// </summary>
    private async Task StopPlaybackAsync()
    {
        if (_playbackCts is not null)
        {
            _playbackCts.Cancel();
            _playbackSignal.Release();
        }

        if (_playbackTask is not null)
        {
            try
            {
                await _playbackTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 消费循环因取消退出：正常收尾。
            }
        }

        _playbackCts?.Dispose();
        _playbackCts = null;
        _playbackTask = null;
        lock (_tailGate)
        {
            _playbackQueue.Invalidate();
            _tails.Clear();
        }

        _sink?.Dispose();
        _sink = null;
        _playbackSignal.Dispose();
        _playbackSignal = new SemaphoreSlim(0);
    }

    /// <summary>累计输出丢弃帧数：会话级丢弃 + 队列侧丢弃（Closed 终帧汇总用）。</summary>
    private long TotalOutputDropped => _outputDropped + _playbackQueue.OutputDropped;
}