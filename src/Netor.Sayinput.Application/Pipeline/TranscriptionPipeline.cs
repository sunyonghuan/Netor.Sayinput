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
            return await TranscribeCoreAsync(samples, bias, currentStatus, ct).ConfigureAwait(false);
        }
        finally
        {
            if (refreshScreen && !ct.IsCancellationRequested)
            {
                QueueScreenRefresh(ct);
            }
        }
    }

    private async Task<TranscriptionOutcome> TranscribeCoreAsync(
        ReadOnlyMemory<float> samples,
        string bias,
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
        catch (Exception ex) when (ex is AsrInferenceException or AsrLoadException)
        {
            // 只留异常类型名会让日志里 74 条 EngineError 全部一模一样，无法判断是供应商空结果、
            // 会话启动失败还是进程内兜底没加载。消息一并带出，面板与日志都能看到真实原因。
            return new TranscriptionOutcome.Dropped(DropReason.EngineError, Describe(ex));
        }

        var text = (result.Text ?? string.Empty).Trim();
        if (!TranscriptionTextFilter.HasValidCharacters(text))
        {
            return new TranscriptionOutcome.Dropped(DropReason.NoValidChars, null);
        }

        if (!JapaneseKoreanGuard.Passes(text, _options.Asr.ChineseEnglishOnly))
        {
            return new TranscriptionOutcome.Dropped(DropReason.JapaneseOrKorean, null);
        }

        if (!ConfidenceFilter.Passes(result.Confidence, _options.Asr.MinConfidence))
        {
            var detail = currentStatus == AppState.NagListening ? "silent" : "cue";
            return new TranscriptionOutcome.Dropped(DropReason.LowConfidence, detail);
        }

        text = ChineseScriptNormalizer.ToSimplified(text, _options.Output.Simplified);
        return new TranscriptionOutcome.Success(new TranscriptionResult
        {
            Text = text,
            Confidence = result.Confidence,
            ElapsedMs = result.ElapsedMs,
        });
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

    private string BuildBias()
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

    private ReadOnlyMemory<float> PadIfShort(AudioSegment segment)
    {
        var rate = segment.SampleRate < 1 ? _options.Audio.SampleRate : segment.SampleRate;
        var minimum = (int)(rate * 0.3);
        if (segment.Samples.Length >= minimum || segment.Samples.Length == 0)
        {
            return segment.Samples;
        }

        var pad = Math.Max(1, (minimum - segment.Samples.Length) / 2);
        var buffer = new float[segment.Samples.Length + (pad * 2)];
        segment.Samples.Span.CopyTo(buffer.AsSpan(pad));
        return buffer;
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
