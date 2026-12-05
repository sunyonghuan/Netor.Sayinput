using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 用 WAV 文件驱动「采集之后」的整条链路：门控 → 入队 → VAD 切句 → 转写 → 过滤 → 整理。
/// 唯一被替换的是采样来源，其余都走与真实麦克风相同的生产类型，所以它能回答「流程通不通」。
/// 不写状态机、不做回填：回填需要前台输入框，本类只把文字产出来。
/// </summary>
public sealed class AudioReplayRunner
{
    private readonly AudioOptions _audio;
    private readonly AsrOptions _asrOptions;
    private readonly OutputOptions _output;
    private readonly PttOptions _ptt;
    private readonly IAsrEngine _asr;
    private readonly IPolishEngine? _polish;
    private readonly string? _sileroModelPath;
    private readonly ILogger _logger;

    public AudioReplayRunner(
        AppOptions options,
        IAsrEngine asr,
        IPolishEngine? polish,
        string? sileroModelPath,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(asr);
        ArgumentNullException.ThrowIfNull(logger);
        _audio = options.Audio;
        _asrOptions = options.Asr;
        _output = options.Output;
        _ptt = options.Ptt;
        _asr = asr;
        _polish = polish;
        _sileroModelPath = sileroModelPath;
        _logger = logger;
    }

    /// <summary>
    /// 一段被丢弃的原因。与 Application 的 <c>DropReason</c> 同名同义：
    /// Infrastructure 不能引用上层，故在此重列。
    /// </summary>
    public enum SegmentDropReason
    {
        LowPeak,

        /// <summary>引擎跑完但没有文本，与 Application 的 <c>NoSpeech</c> 同义。</summary>
        NoSpeech,
        NoValidChars,
        JapaneseOrKorean,
        LowConfidence,
        EngineError,
    }

    /// <summary>一段的最终结果。原文与整理文都留着，丢弃原因单独记。</summary>
    public sealed record ReplaySegment(
        int Index,
        string RawText,
        string? PolishedText,
        SegmentDropReason? DropReason);

    /// <summary>整次回放的汇总。</summary>
    public sealed record ReplayReport(
        int SampleRate,
        double AudioSeconds,
        int Segments,
        int Transcribed,
        IReadOnlyList<ReplaySegment> Items,
        string? Failure)
    {
        public bool Succeeded => Failure is null;
    }

    /// <summary>
    /// 跑一次回放。<paramref name="mode"/> 为空表示不整理，只出原文。
    /// 取消只停止喂音频，已切出的句子仍会转写完成。
    /// </summary>
    public async Task<ReplayReport> RunAsync(
        float[] samples,
        int sampleRate,
        PolishMode? mode,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        }

        var rateMismatch = sampleRate != _audio.SampleRate;
        var normalized = rateMismatch ? Resample(samples, sampleRate, _audio.SampleRate) : samples;
        var effectiveRate = rateMismatch ? _audio.SampleRate : sampleRate;
        if (rateMismatch)
        {
            _logger.LogInformation(
                "[Replay] 采样率 {Source} Hz 与配置 {Target} Hz 不一致，已线性重采样。",
                sampleRate,
                _audio.SampleRate);
        }

        var closed = new List<AudioSegment>();
        await using var source = new WavFileAudioSource(normalized, effectiveRate);
        var queue = new AudioBlockQueue(_audio.QueueCapacity < 1 ? 256 : _audio.QueueCapacity);
        await using var capture = new AudioCapture(source, queue, WavFileAudioSource.DeviceId);
        using var segmenter = SpeechSegmenterFactory.Create(_audio, _ptt, _sileroModelPath, _logger);

        // 不套 AudioPump：它带判活与退避重启，回放源不会设备失效，套上去只会把真实错误盖住。
        // 这里跑同一条「读队列 → 切句」的循环，切句器与门控都是生产实例。
        await FeedAsync(capture, queue, segmenter, source, closed, ct).ConfigureAwait(false);

        // 松手：残余语音必须冲出来，否则最后一句永远不封存（03 §8.2）。
        var tail = Flush(segmenter, effectiveRate);
        if (tail is not null)
        {
            closed.Add(tail);
        }

        var items = new List<ReplaySegment>(closed.Count);
        string? failure = null;
        for (var i = 0; i < closed.Count; i++)
        {
            var (item, itemFailure) = await TranscribeAsync(closed[i], mode, ct).ConfigureAwait(false);
            failure ??= itemFailure;
            items.Add(item with { Index = i + 1 });
        }

        return new ReplayReport(
            effectiveRate,
            normalized.Length / (double)effectiveRate,
            closed.Count,
            items.Count(x => x.DropReason is null),
            items,
            failure);
    }

    private async Task FeedAsync(
        AudioCapture capture,
        AudioBlockQueue queue,
        ISpeechSegmenter segmenter,
        WavFileAudioSource source,
        List<AudioSegment> sink,
        CancellationToken ct)
    {
        capture.PttGate = true;
        try
        {
            await capture.StartAsync(ct).ConfigureAwait(false);
            var idle = System.Diagnostics.Stopwatch.StartNew();
            while (!ct.IsCancellationRequested)
            {
                if (queue.TryRead(out var block))
                {
                    idle.Restart();
                    var segment = segmenter.Accept(block.Samples.Span, block.SampleRate);
                    if (segment is not null)
                    {
                        sink.Add(segment);
                    }

                    continue;
                }

                // 播完再排空队列并留出尾部静音判定时间，然后收工。
                if (!source.IsRunning && idle.Elapsed > TimeSpan.FromMilliseconds(250))
                {
                    break;
                }

                await Task.Delay(10, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            capture.PttGate = false;
        }
    }

    private AudioSegment? Flush(ISpeechSegmenter segmenter, int sampleRate)
    {
        try
        {
            return segmenter.Flush(sampleRate);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[Replay] 收尾冲残余失败。");
            return null;
        }
    }

    /// <summary>
    /// 与 <c>TranscriptionPipeline</c> 同一套过滤：峰值、有效字、日韩、置信度、繁简。
    /// 那份实现属于 Application，Infrastructure 不能引用，所以这里只复用 Domain 的纯逻辑。
    /// </summary>
    private async Task<(ReplaySegment Item, string? Failure)> TranscribeAsync(
        AudioSegment segment,
        PolishMode? mode,
        CancellationToken ct)
    {
        if (AudioPeak.MaxAbs(segment.Samples.Span) < _audio.MinSpeechPeak)
        {
            return (new ReplaySegment(0, string.Empty, null, SegmentDropReason.LowPeak), null);
        }

        // 与 TranscriptionPipeline 同步补静音：回放要能代表生产链路，
        // 否则 CLI 会把真实的短句空结果跳过，测不出问题。
        var padded = SpeechPadding.PadForTranscription(segment.Samples, segment.SampleRate);
        TranscriptionResult result;
        try
        {
            result = await _asr.TranscribeAsync(padded, string.Empty, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AsrEmptyResultException ex)
        {
            // 没听到可识别的话：不是引擎故障，回放必须分开报，否则 CLI 退出码会误导排查方向。
            _logger.LogWarning("[Replay] 转写结果为空：{Message}", ex.Message);
            return (new ReplaySegment(0, string.Empty, null, SegmentDropReason.NoSpeech), null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Replay] 转写失败。");
            return (new ReplaySegment(0, string.Empty, null, SegmentDropReason.EngineError), ex.Message);
        }
        var text = (result.Text ?? string.Empty).Trim();
        if (!TranscriptionTextFilter.HasValidCharacters(text))
        {
            return (new ReplaySegment(0, text, null, SegmentDropReason.NoValidChars), null);
        }

        if (!JapaneseKoreanGuard.Passes(text, _asrOptions.ChineseEnglishOnly))
        {
            return (new ReplaySegment(0, text, null, SegmentDropReason.JapaneseOrKorean), null);
        }

        if (!ConfidenceFilter.Passes(result.Confidence, _asrOptions.MinConfidence))
        {
            return (new ReplaySegment(0, text, null, SegmentDropReason.LowConfidence), null);
        }

        text = ChineseScriptNormalizer.ToSimplified(text, _output.Simplified);
        if (mode is null || _polish is null || !_polish.IsAvailable)
        {
            return (new ReplaySegment(0, text, null, null), null);
        }

        try
        {
            var polished = await _polish.PolishAsync(text, mode.Value, ct).ConfigureAwait(false);
            return (new ReplaySegment(0, text, polished.Text, null), null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 整理失败不影响转写结论：原文已经拿到，两者要分开报告。
            _logger.LogWarning(ex, "[Replay] 整理失败，保留原文。");
            return (new ReplaySegment(0, text, null, null), null);
        }
    }

    private static float[] Resample(float[] source, int sourceRate, int targetRate) =>
        ((ReadOnlySpan<float>)source).ResampleMono(sourceRate, targetRate);
}
