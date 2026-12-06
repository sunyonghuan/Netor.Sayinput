using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>
/// 串行转写：峰值、补静音、偏置、引擎、有效字、日韩、置信度、繁简（04 §3.4，03 §9）。
/// 不改状态机。
/// </summary>
public sealed class TranscriptionPipeline
{
    private readonly IAsrEngine _asr;
    private readonly IBiasComposer _bias;
    private readonly IHotwordProvider _hotwords;
    private readonly AppOptions _options;
    private int _screenRefreshRunning;

    public TranscriptionPipeline(
        IAsrEngine asr,
        IBiasComposer bias,
        IHotwordProvider hotwords,
        AppOptions options)
    {
        _asr = asr;
        _bias = bias;
        _hotwords = hotwords;
        _options = options;
    }

    public async Task<TranscriptionOutcome> RunAsync(
        AudioSegment segment,
        AppState currentStatus,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (AudioPeak.MaxAbs(segment.Samples.Span) < _options.Audio.MinSpeechPeak)
        {
            return new TranscriptionOutcome.Dropped(DropReason.LowPeak, null);
        }

        var samples = PadIfShort(segment);
        var refreshScreen = segment.DurationSeconds >= _options.Hotwords.CommandBiasMaxSeconds;
        var bias = refreshScreen ? BuildBias() : string.Empty;
        try
        {
            // 补过静音后送进引擎的长度已经变了，空结果要报的时长必须用原段，不能用补后的。
            return await TranscribeCoreAsync(samples, bias, segment.DurationSeconds, currentStatus, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            if (refreshScreen && !ct.IsCancellationRequested)
            {
                QueueScreenRefresh(ct);
            }
        }
    }

    /// <summary>
    /// 对一条已有文本做与整段转写完全相同的后置判定：有效字、日韩、置信度、繁简。
    /// <para>
    /// 流式会话的终稿不经过 <see cref="RunAsync"/>（音频已在 <c>Listening</c> 期间推完了），
    /// 但判定规则必须一模一样——否则同一句话会因为走哪条路而得到不同结果。
    /// </para>
    /// </summary>
    public TranscriptionOutcome Evaluate(
        string rawText,
        double? confidence,
        double elapsedMs,
        AppState currentStatus)
    {
        var text = (rawText ?? string.Empty).Trim();
        if (!TranscriptionTextFilter.HasValidCharacters(text))
        {
            return new TranscriptionOutcome.Dropped(DropReason.NoValidChars, null);
        }

        if (!JapaneseKoreanGuard.Passes(text, _options.Asr.ChineseEnglishOnly))
        {
            return new TranscriptionOutcome.Dropped(DropReason.JapaneseOrKorean, null);
        }

        if (!ConfidenceFilter.Passes(confidence, _options.Asr.MinConfidence))
        {
            var detail = currentStatus == AppState.NagListening ? "silent" : "cue";
            return new TranscriptionOutcome.Dropped(DropReason.LowConfidence, detail);
        }

        text = ChineseScriptNormalizer.ToSimplified(text, _options.Output.Simplified);
        return new TranscriptionOutcome.Success(new TranscriptionResult
        {
            Text = text,
            Confidence = confidence,
            ElapsedMs = elapsedMs,
        });
    }

    private async Task<TranscriptionOutcome> TranscribeCoreAsync(
        ReadOnlyMemory<float> samples,
        string bias,
        double originalSeconds,
        AppState currentStatus,
        CancellationToken ct)
    {
        TranscriptionResult result;
        try
        {
            result = await _asr.TranscribeAsync(samples, bias, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AsrEmptyResultException)
        {
            // 引擎跑完了但没有吐出文本。这是「这段没听到可识别的话」，不是故障：
            // 以前它和会话启动失败、供应商报错一起归 EngineError，面板统一显示「转写引擎出错」，
            // 用户排查方向完全被带偏。报原段时长，日志才看得出是短句截断还是长句也听不出。
            return new TranscriptionOutcome.Dropped(DropReason.NoSpeech, FormatSeconds(originalSeconds));
        }
        catch (Exception ex) when (ex is AsrInferenceException or AsrLoadException)
        {
            // 只留异常类型名会让日志里 74 条 EngineError 全部一模一样，无法判断是供应商空结果、
            // 会话启动失败还是进程内兜底没加载。消息一并带出，面板与日志都能看到真实原因。
            return new TranscriptionOutcome.Dropped(DropReason.EngineError, Describe(ex));
        }

        // 判定规则只在 Evaluate 里写一份：流式会话的终稿走同一个入口，
        // 避免两条路径日后各自漂移。
        return Evaluate(result.Text ?? string.Empty, result.Confidence, result.ElapsedMs, currentStatus);
    }

    /// <summary>
    /// 屏幕热词只更新下一句的缓存。不能在转写前同步走 UIAutomation，那一步会把整句识别挡住，崩溃时连进程一起退出。
    /// </summary>
    private void QueueScreenRefresh(CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _screenRefreshRunning, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var pending = Task.Run(() => _hotwords.RefreshScreenAsync(ct), ct);
            _ = ObserveRefresh(pending);
        }
        catch
        {
            Volatile.Write(ref _screenRefreshRunning, 0);
            throw;
        }
    }

    private async Task ObserveRefresh(Task pending)
    {
        try
        {
            await pending.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
        }
        finally
        {
            Volatile.Write(ref _screenRefreshRunning, 0);
        }
    }

    /// <summary>异常类型 + 消息：类型区分引擎/加载，消息给出供应商原文或失败原因。</summary>
    private static string Describe(Exception ex) =>
        string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : $"{ex.GetType().Name}: {ex.Message}";

    private static string FormatSeconds(double seconds) =>
        seconds <= 0 ? string.Empty : $"{seconds:0.00} 秒";

    /// <summary>
    /// 当前热词偏置文本。公开给流式会话在按下时取一次：
    /// 会话一旦建好，中途改偏置对上游无效，必须在开口前定下。
    /// </summary>
    public string BuildBias()
    {
        var snapshot = _hotwords.Capture();
        var commands = new List<string>();
        Add(commands, _options.Commands.Send);
        Add(commands, _options.Commands.ConfirmDialog);
        Add(commands, _options.Commands.Polish);
        Add(commands, _options.Commands.Sleep);
        Add(commands, _options.Commands.CancelSession);
        Add(commands, _options.Commands.Quit);
        Add(commands, _options.Commands.ToDictation);
        Add(commands, _options.Commands.Undo);
        Add(commands, _options.Commands.Backspace);
        Add(commands, _options.Commands.Clear);
        var terms = _bias.Compose(new BiasInput(
            commands,
            snapshot.ScreenTerms,
            snapshot.StaticTerms,
            snapshot.HistoryTerms,
            _options.Hotwords.BiasMaxTerms,
            _options.Hotwords.ScreenMaxTerms,
            _options.Hotwords.StaticMaxTerms));
        return terms.Count == 0 ? string.Empty : string.Join('\n', terms);
    }

    /// <summary>
    /// 短句补静音。理由见 <see cref="SpeechPadding"/>：真正缺的是开头那段静音锚点，
    /// 只把总长拉长并不管用（实测补到 1.2 秒仍然空结果）。
    /// </summary>
    private ReadOnlyMemory<float> PadIfShort(AudioSegment segment)
    {
        var rate = segment.SampleRate < 1 ? _options.Audio.SampleRate : segment.SampleRate;
        return SpeechPadding.PadForTranscription(segment.Samples, rate);
    }

    private static void Add(List<string> target, IReadOnlyList<string>? words)
    {
        if (words is null)
        {
            return;
        }

        target.AddRange(words);
    }
}
