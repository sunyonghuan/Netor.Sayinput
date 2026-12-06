using System.Text;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Application.Speech;

/// <summary>
/// PTT 期间边录边推的流式转写协调器（语音识别/策划/02 §4–§5）。
/// <para>
/// 职责有三个，都在 <c>Listening</c> 期间完成，不碰状态机：
/// 按下时开会话并把音频灌进缓存、收到 Partial 时转发草稿、松手时封口并等终稿。
/// 终稿仍然交给原有的 <see cref="Pipeline.TranscriptionPipeline"/> 后续处理
/// （有效字、日韩、置信度、繁简），保证只有一套判定逻辑。
/// </para>
/// <para>
/// 不可流式时整个过程完全跳过，音频照旧走 VAD → 整段转写，即 L0 路径不变（AC-6）。
/// </para>
/// </summary>
public interface IStreamingTranscriptionCoordinator : IStreamingAudioTap
{
    /// <summary>当前是否有活动会话。false 时 <see cref="Accept"/> 不做事。</summary>
    bool IsActive { get; }

    /// <summary>
    /// 开会话。只有 <see cref="IStreamingAsrSource.CanStream"/> 为真且用户开了实时预览时才真正开；
    /// 返回是否开启。
    /// </summary>
    bool TryStart(string biasContext);

    /// <summary>
    /// 封口并等终稿。返回拼好的整句文本；未开会话、上游无终稿或失败时返回 null，
    /// 调用方据此退回整段转写。
    /// </summary>
    Task<string?> SealAsync(CancellationToken ct);

    /// <summary>丢弃当前会话（取消、闲置、退出）。</summary>
    Task CancelAsync(CancellationToken ct);

    /// <summary>
    /// 暂存一个被流式会话拦下的 VAD 段（语音识别/策划/02 §6.1）。
    /// <para>
    /// 会话成功时这些段是冗余的（音频已经随流推上去了），必须丢掉；
    /// 但在终稿拿不到时它们是唯一的退路——那时 VAD 段早已被跳过，不存就真的没东西可转。
    /// 这就是「先留着、成则弃、败则用」的取舍。
    /// </para>
    /// </summary>
    void HoldSegment(AudioSegment segment);

    /// <summary>
    /// 取走暂存的段并清空。封口失败后由执行器调用，把这段音频走完整段转写。
    /// </summary>
    IReadOnlyList<AudioSegment> TakeHeldSegments();

    /// <summary>
    /// 只清掉面板上的未定稿草稿，不动会话。
    /// 用于终稿被丢弃、命令词命中这类「不会落缓冲」的分支：
    /// <c>TextBufferService.Add</c> 的同锁收尾在这些分支上根本没执行，
    /// 不显式清就会把上一句的草稿一直挂在面板上。
    /// </summary>
    void ClearPreview();

}

public sealed class StreamingTranscriptionCoordinator : IStreamingTranscriptionCoordinator, IAsyncDisposable
{
    private readonly IStreamingAsrSource? _source;
    private readonly ITranscriptionPreviewSink? _preview;
    private readonly AppOptions _options;
    private readonly ILogger<StreamingTranscriptionCoordinator> _logger;
    private readonly object _gate = new();

    private IStreamingAsrSession? _session;
    private CancellationTokenSource? _read;
    private Task? _reader;

    /// <summary>已收到的终稿，按段号排序后拼接。</summary>
    private readonly SortedDictionary<int, string> _finals = new();

    /// <summary>
    /// 被流式会话拦下的 VAD 段。只在终稿拿不到时当作退路，成功或取消时丢掉。
    /// 正常一次按压只有一两段，不会长。
    /// </summary>
    private readonly List<AudioSegment> _held = new();

    /// <summary>最新一条快照，用于终稿到达后清空草稿。</summary>
    private string _draft = string.Empty;

    public StreamingTranscriptionCoordinator(
        IStreamingAsrSource? source,
        ITranscriptionPreviewSink? preview,
        AppOptions options,
        ILogger<StreamingTranscriptionCoordinator>? logger = null)
    {
        _source = source;
        _source = source;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        // 关掉预览时直接不持有 Sink：会话照常推流、终稿照常落缓冲，只是不上屏草稿。
        // 比在每个 Publish 前面加判断少一处漏写的机会。
        _preview = options.Asr.StreamingPreview ? preview : null;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<StreamingTranscriptionCoordinator>.Instance;
    }

    public bool IsActive
    {
        get
        {
            lock (_gate)
            {
                return _session is not null;
            }
        }
    }

    public bool TryStart(string biasContext)
    {
        // 开关是两个：StreamingTranscribe 决定「音频推不推流」，StreamingPreview 决定「草稿上不上屏」。
        // 这里看后者；只推流不生草稿的组合由构造时把 _preview 置 null 实现（04 §4.2.2）。
        if (_source is null || !_options.Asr.StreamingTranscribe)
        {
            return false;
        }

        if (!_source.CanStream)
        {
            return false;
        }

        IStreamingAsrSession session;
        try
        {
            session = _source.CreateSession();
        }
        catch (InvalidOperationException ex)
        {
            // 取消选中供应商、回落本地等竞态都会走到这里。不记 Error：这是可预期的降级，
            // 音频仍然完整走过 VAD，终稿不受影响。
            _logger.LogDebug("流式会话未开启：{Reason}", ex.Message);
            return false;
        }

        lock (_gate)
        {
            if (_session is not null)
            {
                return false;
            }

            _finals.Clear();
            _draft = string.Empty;
            // 上一次按压的暂存段绝不能跨会话存活：那会把上一句的音频当成本次的退路转出来。
            _held.Clear();
            _session = session;
            _read = new CancellationTokenSource();
            var token = _read.Token;
            _reader = Task.Run(() => ReadEventsAsync(session, token), CancellationToken.None);
        }

        // StartAsync 内部只起泵任务，不 await 握手；这里不等待，用户按下的第一秒照常录音。
        var options = new SpeechSessionOptions
        {
            Language = "zh",
            Hotwords = SplitHotwords(biasContext),
        };
        _ = session.StartAsync(options, CancellationToken.None);
        _logger.LogInformation("[Streaming] 流式会话已开启");
        return true;
    }

    public void Accept(ReadOnlySpan<float> samples, int sampleRate)
    {
        IStreamingAsrSession? session;
        lock (_gate)
        {
            session = _session;
        }

        // 已封口或未开始都直接丢弃。判空在锁外：回调路径要尽量短（02 §6.2 T1）。
        if (session is null || !session.IsStarted)
        {
            return;
        }

        session.Push(samples, sampleRate);
    }

    public async Task<string?> SealAsync(CancellationToken ct)
    {
        IStreamingAsrSession? session;
        Task? reader;
        lock (_gate)
        {
            session = _session;
            reader = _reader;
            _session = null;
            _reader = null;
        }

        if (session is null)
        {
            return null;
        }

        try
        {
            await session.SealAsync(ct).ConfigureAwait(false);
            if (reader is not null)
            {
                await reader.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is SpeechStreamStartException or IOException)
        {
            _logger.LogWarning(ex, "[Streaming] 封口失败，退回整段转写");
            return null;
        }
        finally
        {
            await DisposeSessionAsync(session).ConfigureAwait(false);
        }

        string text;
        lock (_gate)
        {
            text = string.Concat(_finals.Values).Trim();
            // 终稿已到手，草稿层收尾。放在同一次加锁里，避免和 ReadEventsAsync 的收尾交错。
            if (_preview is not null)
            {
                _preview.Publish(new TranscriptionPreview
                {
                    Commit = text,
                    Draft = string.Empty,
                    SegmentId = _finals.Count,
                });
            }

            _finals.Clear();
            _draft = string.Empty;
            // 只有真拿到终稿才能丢掉暂存段：无终稿时它们是唯一的退路，
            // 在这里无条件清掉，执行器退回整段转写时就无音频可用。
            if (text.Length > 0)
            {
                _held.Clear();
            }
        }

        if (text.Length == 0)
        {
            _logger.LogInformation("[Streaming] 上游无终稿，退回整段转写");
            return null;
        }

        _logger.LogInformation("[Streaming] 流式会话得到终稿，{Length} 字", text.Length);
        return text;
    }

    public async Task CancelAsync(CancellationToken ct)
    {
        IStreamingAsrSession? session;
        lock (_gate)
        {
            session = _session;
            _session = null;
            _reader = null;
            _finals.Clear();
            _draft = string.Empty;
            _held.Clear();
        }

        if (session is null)
        {
            return;
        }

        await DisposeSessionAsync(session).ConfigureAwait(false);
    }

    public void ClearPreview()
    {
        lock (_gate)
        {
            _draft = string.Empty;
        }

        // Sink 自身也是线程安全的（实现方同一把锁），这里不持锁调用，避免跨组件嵌套加锁。
        _preview?.Complete();
    }

    public void HoldSegment(AudioSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        lock (_gate)
        {
            // 只在会话期间暂存。会话已经关掉时存下来没人会取，只会一路带到下次按压。
            if (_session is null)
            {
                return;
            }

            _held.Add(segment);
        }
    }

    public IReadOnlyList<AudioSegment> TakeHeldSegments()
    {
        lock (_gate)
        {
            if (_held.Count == 0)
            {
                return Array.Empty<AudioSegment>();
            }

            var taken = _held.ToArray();
            _held.Clear();
            return taken;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CancelAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task ReadEventsAsync(IStreamingAsrSession session, CancellationToken ct)
    {
        try
        {
            await foreach (var evt in session.ReadAsync(ct).ConfigureAwait(false))
            {
                switch (evt)
                {
                    case SpeechStreamEvent.Partial partial:
                        PublishDraft(partial.SegmentId, partial.Text);
                        break;

                    case SpeechStreamEvent.Final final:
                        OnFinal(final);
                        break;

                    case SpeechStreamEvent.Failed failed:
                        _logger.LogWarning("[Streaming] 上游报告失败：{Message}", failed.Message);
                        break;

                    case SpeechStreamEvent.Closed:
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Streaming] 事件流异常结束");
        }
    }

    private void OnFinal(SpeechStreamEvent.Final final)
    {
        lock (_gate)
        {
            _finals[final.SegmentId] = final.Text;
            var commit = string.Concat(_finals.Values);

            // 终稿到手，草稿层清空但**不**收尾：等整句落进缓冲再 Complete，避免闪一帧空白。
            _draft = string.Empty;

            if (_preview is not null)
            {
                _preview.Publish(new TranscriptionPreview
                {
                    Commit = commit,
                    Draft = string.Empty,
                    SegmentId = final.SegmentId,
                });
            }
        }
    }

    private void PublishDraft(int segmentId, string text)
    {
        lock (_gate)
        {
            // 快照是覆盖式的，直接整条替换，绝不与上一条拼接。
            _draft = text;
            var commit = string.Concat(_finals.Values);

            _preview?.Publish(new TranscriptionPreview
            {
                Commit = commit,
                Draft = _draft,
                SegmentId = segmentId,
            });
        }
    }

    private async Task DisposeSessionAsync(IStreamingAsrSession session)
    {
        try
        {
            if (_read is not null)
            {
                await _read.CancelAsync().ConfigureAwait(false);
            }
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Streaming] 会话释放异常");
        }

        _read?.Dispose();
        _read = null;
    }

    private static IReadOnlyList<string>? SplitHotwords(string? biasContext)
    {
        if (string.IsNullOrWhiteSpace(biasContext))
        {
            return null;
        }

        var words = biasContext
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return words.Length == 0 ? null : words;
    }
}
