namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// RealtimeSession 本地播放分部（7b 批）：播放 sink 接线、待播队列消费循环、
/// 输出入队 / 打断 / 收尾。上游回调把 PCM 拷贝入队，消费线程出队送 sink；
/// 打断 = 清队 + 代次失效 + 设备缓冲清空。本批只提供成员，接线由下一批完成。
/// 下行 PCM 重新分帧为 960B/20ms 定长帧后入队（协议 §5）。
/// </summary>
internal sealed partial class RealtimeSession
{
    /// <summary>有界待播队列：容量上限 + 代次失效 + 丢弃计数，消费线程与回调线程并发访问。</summary>
    private readonly PlaybackQueue _playbackQueue = new();

    /// <summary>本地播放 sink；null 表示尚未启动播放（<see cref="StartPlayback"/> 惰性创建）。</summary>
    private IPlaybackSink? _sink;

    /// <summary>播放消费循环的取消源；随 <see cref="StopPlaybackAsync"/> 取消并置 null。</summary>
    private CancellationTokenSource? _playbackCts;

    /// <summary>播放消费循环任务；null 表示循环未启动或已收尾。</summary>
    private Task? _playbackTask;

    /// <summary>输出播放总开关；false 时下行音频计数丢弃（预留静音 / 降级配置用）。</summary>
    private bool _outputEnabled = true;

    /// <summary>不足一帧的残余字节；仅上游接收循环线程访问，无需加锁。</summary>
    private readonly List<byte> _residual = [];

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
    /// sink 为 null 或不支持时帧已出队，视为丢弃并计入 <c>_outputDropped</c>。
    /// sink.Play 返回实际写入字节，返回 0 时同样计丢弃。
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
                    var sink = _sink;
                    if (sink is null || !sink.IsSupported)
                    {
                        _outputDropped++; // 帧已取出但无处可播：计丢弃。
                        continue;
                    }

                    var written = sink.Play(frame.Pcm);
                    if (written <= 0)
                    {
                        _outputDropped++; // 帧已出队但设备未接收：计丢弃（未实际播放不得计为已播）。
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
    /// 下行音频入队（上游回调线程调用）：输出关闭、sink 未启动或不支持时计数丢弃；
    /// 否则累积进残余缓冲并按 960B（24kHz S16LE 20ms）定长分帧入队（协议 §5），
    /// 不足一帧的尾部留在 <c>_residual</c> 等待下一块。
    /// </summary>
    private void EnqueueOutputAudio(ReadOnlyMemory<byte> pcm)
    {
        if (!_outputEnabled || _sink is null || !_sink.IsSupported)
        {
            _outputDropped++;
            return;
        }

        _residual.AddRange(pcm.ToArray()); // 上游 delta 块大小不定，先拷贝累积再切定长帧。
        while (_residual.Count >= 960)
        {
            var frame = _residual.GetRange(0, 960).ToArray();
            _playbackQueue.Enqueue(frame);
            _residual.RemoveRange(0, 960);
        }
    }

    /// <summary>打断播放：清队 + 代次失效（在途旧代次帧出队即丢）+ 清空设备待播缓冲。</summary>
    private void InterruptPlayback()
    {
        _residual.Clear(); // 打断丢弃不足一帧的残余字节。
        _playbackQueue.Invalidate();
        _sink?.Reset();
    }

    /// <summary>
    /// 停止播放并释放资源（SessionClose / EOF / 断连收尾用，幂等）：
    /// 取消并等待消费循环退出（吞取消异常），代次失效清队，释放 sink。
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
        _sink?.Dispose();
        _sink = null;
    }

    /// <summary>累计输出丢弃帧数：会话级丢弃 + 队列侧丢弃（Closed 终帧汇总用）。</summary>
    private long TotalOutputDropped => _outputDropped + _playbackQueue.OutputDropped;
}