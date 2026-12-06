using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// <see cref="IStreamingAsrSession"/> 的实现：把采集音频边收边推给适配子进程，并把下行事件转发给上层
/// （语音识别/策划/02 §2–§3）。
/// <para>
/// 关键点是**建连不挡采集**。PTT 按下到上游连上约 1.8 秒，而人在这段时间里已经在说话。
/// 因此 <see cref="Push"/> 只做编码与入队，握手在内部泵任务里跑；
/// 就绪前积压的帧随后按序补推，开头那两秒的字不会因为等握手而丢掉。
/// </para>
/// </summary>
public sealed class ProviderStreamingSession : IStreamingAsrSession
{
    /// <summary>每帧样本数：1280 字节 s16le / 2 = 640 样本 = 40 ms @ 16 kHz。</summary>
    private const int SamplesPerFrame = SpeechFrameType.AudioChunkBytes / sizeof(short);

    /// <summary>积压上限按 80 秒音频算（2000 帧 × 40 ms）。正常 PTT 段远低于此。</summary>
    private const int MaxQueuedFrames = 2000;

    private readonly ISpeechStreamClient _stream;
    private readonly ProviderDescriptor _provider;
    private readonly ILogger _logger;

    private readonly Channel<byte[]> _audio = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(MaxQueuedFrames)
        {
            // 丢最新的、保留前缀：识别按时间顺序推进，缺尾巴只是少几个字，
            // 丢掉开头会让整段偏移，比少字更糟。
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false,
        });

    private readonly Channel<SpeechStreamEvent> _events = Channel.CreateUnbounded<SpeechStreamEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    /// <summary>不足一帧的残留样本，跨 <see cref="Push"/> 调用累积。</summary>
    private readonly float[] _leftover = new float[SamplesPerFrame];
    private readonly object _frameGate = new();

    private int _leftoverLength;
    private int _started;
    private int _droppedFrames;
    private int _disposed;
    private SpeechSessionOptions? _options;
    private CancellationTokenSource? _pump;
    private Task? _pumpTask;

    public ProviderStreamingSession(
        ISpeechStreamClient stream,
        ProviderDescriptor provider,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(logger);
        _stream = stream;
        _provider = provider;
        _logger = logger;
    }

    public bool IsStarted => Volatile.Read(ref _started) != 0;

    /// <summary>因积压超限被丢弃的帧数，仅用于诊断。</summary>
    internal int DroppedFrames => Volatile.Read(ref _droppedFrames);

    public Task StartAsync(SpeechSessionOptions options, CancellationToken ct)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(options);

        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return Task.CompletedTask;
        }

        _options = options;
        _pump = new CancellationTokenSource();
        _pumpTask = Task.Run(() => PumpAsync(_pump.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public void Push(ReadOnlySpan<float> samples, int sampleRate)
    {
        if (Volatile.Read(ref _started) == 0 || samples.IsEmpty)
        {
            return;
        }

        // 供应商协议只接受 16 kHz / mono / s16le；采样率不符时宁可丢帧也不送错格式，
        // 送错会让上游按错误速率解码，出的是乱码而不是缺字。
        if (sampleRate != 16000)
        {
            return;
        }

        lock (_frameGate)
        {
            AppendSamples(samples);
        }
    }

    public IAsyncEnumerable<SpeechStreamEvent> ReadAsync(CancellationToken ct) =>
        _events.Reader.ReadAllAsync(ct);

    public async Task SealAsync(CancellationToken ct)
    {
        // 尾帧不足一帧也要发出去，否则最后几十毫秒的词会被吞掉。
        lock (_frameGate)
        {
            if (_leftoverLength > 0)
            {
                EnqueueFrame(_leftover, _leftoverLength);
                _leftoverLength = 0;
            }
        }

        // 音频通道结束 → 泵任务里的 StreamAsync 会发 SessionEnd 并读到 Closed 才收工。
        _audio.Writer.TryComplete();

        if (_pumpTask is not null)
        {
            await _pumpTask.ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_pump is not null)
        {
            try
            {
                await _pump.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (_pumpTask is not null)
        {
            try
            {
                await _pumpTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _audio.Writer.TryComplete();
        _events.Writer.TryComplete();
        _pump?.Dispose();
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        var options = _options ?? new SpeechSessionOptions();
        try
        {
            await foreach (var evt in _stream.StreamAsync(options, ReadAudioAsync(ct), ct).ConfigureAwait(false))
            {
                _events.Writer.TryWrite(evt);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // 泵任务里的异常不能往上抛：没有人 await 它，抛了就变成未观察异常。
            // 转成协议事件，上层的失败处理与整段转写完全一致。
            _logger.LogWarning(ex, "供应商 {Id} 流式会话异常结束", _provider.Id);
            _events.Writer.TryWrite(new SpeechStreamEvent.Failed(0, ex.Message, true));
        }
        finally
        {
            var dropped = Volatile.Read(ref _droppedFrames);
            if (dropped > 0)
            {
                _logger.LogWarning(
                    "供应商 {Id} 流式会话积压超限，丢弃 {Count} 帧（约 {Seconds:0.0} 秒）",
                    _provider.Id,
                    dropped,
                    dropped * 0.04);
            }

            _events.Writer.TryComplete();
        }
    }

    private async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAudioAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var frame in _audio.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            yield return frame;
        }
    }

    /// <summary>
    /// 把样本追加到残留缓冲。凑满一帧就立即切走入队，因此残留长度恒小于一帧，
    /// 不需要额外的「先排空再追加」步骤。
    /// </summary>
    private void AppendSamples(ReadOnlySpan<float> source)
    {
        while (!source.IsEmpty)
        {
            var room = SamplesPerFrame - _leftoverLength;
            var take = Math.Min(room, source.Length);
            source[..take].CopyTo(_leftover.AsSpan(_leftoverLength));
            _leftoverLength += take;
            source = source[take..];

            if (_leftoverLength == SamplesPerFrame)
            {
                EnqueueFrame(_leftover, SamplesPerFrame);
                _leftoverLength = 0;
            }
        }
    }

    private void EnqueueFrame(ReadOnlySpan<float> samples, int length)
    {
        var frame = new byte[SpeechFrameType.AudioChunkBytes];
        ProviderAsrEngine.WriteChunk(samples[..length], frame);

        if (!_audio.Writer.TryWrite(frame))
        {
            Interlocked.Increment(ref _droppedFrames);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}
