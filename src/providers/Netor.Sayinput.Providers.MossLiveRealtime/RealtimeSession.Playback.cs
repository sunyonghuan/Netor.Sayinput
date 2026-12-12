namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>待播帧负载：960B/20ms 定长 PCM 与上游归属（回执须用上游原始 ID，定稿 06 §6）。</summary>
/// <param name="Pcm">24kHz S16LE PCM 字节（960B 定长帧）。</param>
/// <param name="RunId">上游原始 run_id。</param>
/// <param name="TurnId">上游原始 turn_id。</param>
/// <param name="ChunkId">上游原始 chunk_id。</param>
internal readonly record struct PlaybackItem(byte[] Pcm, string RunId, string TurnId, long ChunkId);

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
    private readonly PlaybackTracker _playbackTracker = new();

    /// <summary>本地播放 sink；null 表示尚未启动播放（<see cref="StartPlayback"/> 惰性创建）。</summary>
    private IPlaybackSink? _sink;

    /// <summary>播放消费循环的取消源；随 <see cref="StopPlaybackAsync"/> 取消并置 null。</summary>
    private CancellationTokenSource? _playbackCts;

    /// <summary>播放消费循环任务；null 表示循环未启动或已收尾。</summary>
    private Task? _playbackTask;

    /// <summary>输出播放总开关；false 时下行音频计数丢弃（预留静音 / 降级配置用）。</summary>
    private bool _outputEnabled = true;

    /// <summary>不足一帧的残余字节，按 chunk 分段登记归属；入队在上游接收线程，打断清理可能来自读循环线程（沿用 7b 语义）。</summary>
    private readonly List<(byte[] Bytes, string RunId, string TurnId, long ChunkId)> _residual = [];

    /// <summary>首段内已被切帧消费的字节偏移。</summary>
    private int _residualOffset;

    /// <summary>残余缓冲未消费字节总数（各段长度和减去首段偏移）。</summary>
    private int _residualCount;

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
            _playbackTask = Task.Run(() => PlaybackLoopAsync(_playbackCts.Token));
        }
    }

    /// <summary>
    /// 播放消费循环：出队当前代次帧送 sink；队空时短延时轮询（10ms）。
    /// sink.Play 返回实际写入字节后按帧归属累计（回执由 tracker 判定）；未写入则计丢弃且不发回执；
    /// sink 为 null 或不支持时帧已出队，只计丢弃不发回执（未实际播放不得伪造）。
    /// 取消（<see cref="OperationCanceledException"/>）为正常收尾，不向外抛。
    /// </summary>
    private async Task PlaybackLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_playbackQueue.TryDequeue(out var frame))
                {
                    var item = frame.Payload;
                    var sink = _sink;
                    if (sink is null || !sink.IsSupported)
                    {
                        _outputDropped++; // 帧已取出但无处可播：计丢弃，不发回执。
                        continue;
                    }

                    var written = sink.Play(item.Pcm);
                    if (written > 0)
                    {
                        _playbackTracker.OnBytesPlayed(frame.Generation, item.RunId, item.TurnId, item.ChunkId, written);
                    }
                    else
                    {
                        _outputDropped++; // 帧已出队但设备未接收：计丢弃，不发回执（未实际播放不得伪造）。
                    }
                }
                else
                {
                    await Task.Delay(10, ct).ConfigureAwait(false);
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
    /// 不足一帧的尾部留在 <c>_residual</c> 等待下一块。
    /// </summary>
    private void EnqueueOutputAudio(ReadOnlyMemory<byte> pcm, string runId, string turnId, long chunkId)
    {
        _playbackTracker.OnChunkEnqueued(runId, turnId, chunkId, pcm.Length);
        if (!_outputEnabled || _sink is null || !_sink.IsSupported)
        {
            _outputDropped++;
            return;
        }

        _residual.Add((pcm.ToArray(), runId, turnId, chunkId)); // 上游 delta 块大小不定，先拷贝累积再切定长帧。
        _residualCount += pcm.Length;
        while (_residualCount >= 960)
        {
            _playbackQueue.Enqueue(TakeFrame());
        }
    }

    /// <summary>
    /// 从残余分段消费 960 字节拼一帧并定归属：按字节多数归属——一帧跨两 chunk 时
    /// 归入贡献字节较多的 chunk（误差 ≤20ms，定稿 06 §6 裁定可接受）。
    /// </summary>
    private PlaybackItem TakeFrame()
    {
        var pcm = new byte[960];
        var filled = 0;
        var counts = new Dictionary<(string RunId, string TurnId, long ChunkId), int>();
        while (filled < pcm.Length)
        {
            var segment = _residual[0];
            var take = Math.Min(pcm.Length - filled, segment.Bytes.Length - _residualOffset);
            segment.Bytes.AsSpan(_residualOffset, take).CopyTo(pcm.AsSpan(filled));
            filled += take;
            _residualOffset += take;
            _residualCount -= take;
            var key = (segment.RunId, segment.TurnId, segment.ChunkId);
            counts[key] = counts.TryGetValue(key, out var current) ? current + take : take;
            if (_residualOffset == segment.Bytes.Length)
            {
                _residual.RemoveAt(0);
                _residualOffset = 0;
            }
        }

        var best = (RunId: string.Empty, TurnId: string.Empty, ChunkId: 0L);
        var bestBytes = -1;
        foreach (var (key, bytes) in counts)
        {
            if (bytes > bestBytes)
            {
                best = key;
                bestBytes = bytes;
            }
        }

        return new PlaybackItem(pcm, best.RunId, best.TurnId, best.ChunkId);
    }

    /// <summary>
    /// 打断播放：清残余 + 代次失效并取出未播帧折算归属交 tracker 结算
    /// （兜底 chunk 回执 + 队首未完成 chunk 的 playback.stopped）+ 清空设备待播缓冲。
    /// </summary>
    /// <param name="reason">打断原因（upstreamInterrupted / explicitCancel），透传 playback.stopped。</param>
    private void InterruptPlayback(string reason)
    {
        _residual.Clear(); // 打断丢弃不足一帧的残余字节。
        _residualOffset = 0;
        _residualCount = 0;
        var drainedFrames = _playbackQueue.InvalidateAndDrain();
        _playbackTracker.AdvanceGeneration(); // 旧代次在途 OnBytesPlayed 失效。
        var drained = new List<(string RunId, string TurnId, long ChunkId, int Bytes)>(drainedFrames.Count);
        foreach (var frame in drainedFrames)
        {
            var item = frame.Payload;
            drained.Add((item.RunId, item.TurnId, item.ChunkId, item.Pcm.Length));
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
        _playbackQueue.Invalidate();
        _residual.Clear();
        _residualOffset = 0;
        _residualCount = 0;
        _sink?.Dispose();
        _sink = null;
    }

    /// <summary>累计输出丢弃帧数：会话级丢弃 + 队列侧丢弃（Closed 终帧汇总用）。</summary>
    private long TotalOutputDropped => _outputDropped + _playbackQueue.OutputDropped;
}