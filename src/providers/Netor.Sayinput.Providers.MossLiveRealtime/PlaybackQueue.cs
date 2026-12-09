namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>待播音频帧：PCM 字节负载与入队时的代次号。</summary>
/// <param name="Pcm">16-bit PCM 音频字节（原样透传，不做拷贝）。</param>
/// <param name="Generation">入队时的代次号，用于打断后丢弃旧代次残帧。</param>
public readonly record struct PlaybackFrame(byte[] Pcm, long Generation);

/// <summary>
/// 有界待播队列：容量上限 + 代次失效 + 丢弃计数，平台无关纯逻辑，不依赖 WASAPI。
/// 满队时丢最旧一帧并计数；<see cref="Invalidate"/> 递增代次并清空队列（打断语义，
/// 旧代次全部作废）；出队时跳过旧代次残帧并计数。
/// 线程模型：消费线程与上游回调线程并发访问，全部状态变更用同一把 lock 保护。
/// </summary>
public sealed class PlaybackQueue
{
    private readonly object _gate = new();
    private readonly Queue<PlaybackFrame> _frames;
    private readonly int _capacity;
    private long _currentGeneration;
    private long _outputDropped;

    /// <summary>创建待播队列；<paramref name="capacity"/> 为帧数上限，必须为正数。</summary>
    /// <param name="capacity">队列容量（帧数），默认 100。</param>
    public PlaybackQueue(int capacity = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _frames = new Queue<PlaybackFrame>(capacity);
    }

    /// <summary>当前代次号，初始 0；每次 <see cref="Invalidate"/> 递增。</summary>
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

    /// <summary>累计丢弃帧数：满队挤掉、代次失效清队与出队跳过旧代次帧均计入。</summary>
    public long OutputDropped
    {
        get
        {
            lock (_gate)
            {
                return _outputDropped;
            }
        }
    }

    /// <summary>队列中当前待播帧数（含可能残留的旧代次帧）。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _frames.Count;
            }
        }
    }

    /// <summary>
    /// 入队一帧 PCM，打上 <see cref="CurrentGeneration"/>。
    /// 队列已满时移除最旧一帧并使 <see cref="OutputDropped"/> 加一。
    /// </summary>
    /// <param name="Pcm">待播 PCM 字节；null 时抛 <see cref="ArgumentNullException"/>。</param>
    public void Enqueue(byte[] pcm)
    {
        ArgumentNullException.ThrowIfNull(pcm);
        lock (_gate)
        {
            if (_frames.Count >= _capacity)
            {
                _frames.Dequeue();
                _outputDropped++;
            }

            _frames.Enqueue(new PlaybackFrame(pcm, _currentGeneration));
        }
    }

    /// <summary>
    /// 尝试取出一帧当前代次的待播音频。旧代次残帧被丢弃并使
    /// <see cref="OutputDropped"/> 加一，继续取下一帧，直到取到当前代次帧或队空。
    /// </summary>
    /// <param name="frame">取到的帧；队空时为默认值。</param>
    /// <returns>取到当前代次帧返回 true；队空返回 false。</returns>
    public bool TryDequeue(out PlaybackFrame frame)
    {
        lock (_gate)
        {
            while (_frames.Count > 0)
            {
                var candidate = _frames.Dequeue();
                if (candidate.Generation == _currentGeneration)
                {
                    frame = candidate;
                    return true;
                }

                _outputDropped++;
            }

            frame = default;
            return false;
        }
    }

    /// <summary>
    /// 打断：代次号加一，队列中剩余帧全部作废并计入 <see cref="OutputDropped"/>，
    /// 随后清空队列。此后旧代次入队的在途帧会在出队时被丢弃。
    /// </summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _currentGeneration++;
            _outputDropped += _frames.Count;
            _frames.Clear();
        }
    }

    /// <summary>会话重开时重置：代次加一、清空队列并将丢弃计数归零（Closed 终帧按会话计数，不跨会话累计）。</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _currentGeneration++;
            _frames.Clear();
            _outputDropped = 0;
        }
    }
}