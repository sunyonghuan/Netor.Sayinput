using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.Speech;
using Netor.Sayinput.Application.Realtime;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>唯一读取管道事件并调用状态机的服务。</summary>
public sealed class PipelineHostedService
{
    private readonly PipelineChannel _channel;
    private readonly AppStateMachine _machine;
    private readonly IPipelineEffectSink _sink;
    private readonly IPipelineEffectExecutor? _executor;
    private readonly DeferredSegmentQueue? _deferred;
    private readonly InputMode _inputMode;
    private readonly IPttSessionOrchestrator? _sessions;
    private readonly IStreamingTranscriptionCoordinator? _streaming;
    private readonly IAssistantWakeHandler? _assistant;
    private readonly ISpeechService? _speech;
    private readonly bool _assistantAllowDictationFallback;
    private readonly ILogger<PipelineHostedService> _logger;

    // 助理唤醒确认词轮转游标：与状态机热唤醒一致按序轮换，避免每次都说同一句。
    private int _assistantWakeCueIndex;

    public PipelineHostedService(
        PipelineChannel channel,
        AppStateMachine machine,
        IPipelineEffectSink? sink = null,
        IPipelineEffectExecutor? executor = null,
        DeferredSegmentQueue? deferred = null,
        AppOptions? options = null,
        IPttSessionOrchestrator? sessions = null,
        ILogger<PipelineHostedService>? logger = null,
        IStreamingTranscriptionCoordinator? streaming = null,
        IAssistantWakeHandler? assistant = null,
        ISpeechService? speech = null)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(machine);
        _channel = channel;
        _machine = machine;
        _sink = sink ?? NullPipelineEffectSink.Instance;
        _executor = executor;
        _deferred = deferred;
        _inputMode = options?.InputMode ?? InputMode.PushToTalk;
        _sessions = sessions;
        _streaming = streaming;
        _assistant = assistant;
        _speech = speech;
        _assistantAllowDictationFallback = options?.Assistant.AllowDictationFallback ?? true;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<PipelineHostedService>.Instance;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var pipelineEvent in _channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await HandleAsync(pipelineEvent, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task<bool> HandleAsync(PipelineEvent pipelineEvent, CancellationToken cancellationToken)
    {
        var eventType = pipelineEvent.GetType().Name;
        // PTT 抢占（主程序接线设计 §1 约束一）：助理会话活跃时先结束它再放行听写；
        // allowDictationFallback=false 时不结束会话，本次 PTT 被忽略。
        if (pipelineEvent is PttPressedEvent && _assistant is { IsActive: true })
        {
            var allowFallback = _assistantAllowDictationFallback;
            if (!await _assistant.PreemptForPttAsync(allowFallback, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }
        }

        if (pipelineEvent is PttReleasedEvent && _sessions is { IsActive: true })
        {
            await _sessions.StopAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        // 流式会话持有本轮全部音频，VAD 段是同一段声音的另一种切法。
        // 两者都送下去就是同一句话进缓冲两次，而且两份文本的分段边界不同，拼起来是错的。
        // 在这里拦而不在状态机里拦：Listening 不该因为「段被跳过了」而跑进 Transcribing。
        //
        // 段本身不丢：交给协调器暂存。会话成功时它是冗余的（音频已随流推上去），
        // 终稿拿不到时它是唯一退路——那时这些段早已被跳过，不存就真的没东西可转了。
        if (pipelineEvent is SegmentReadyEvent held
            && _streaming is { IsActive: true }
            && !ShouldDropDeferred(held))
        {
            // 日志保持英文：服务层的中文字面量要走资源，架构测试会拦（UiTextTests）。
            // 用 INFO 而不是 Debug：这一行是「本段被拦下了」的唯一证据，默认级别看不到时，
            // 排查现场会呈现「日志干净、但一个字都没出」，曾因此把静默缺陷误判成模型问题。
            _logger.LogInformation(
                "[Pipeline] Holding VAD segment {Seconds:0.00}s while streaming",
                held.Segment.DurationSeconds);
            _streaming.HoldSegment(held.Segment);
            return true;
        }

        // 助理模式分流（主程序接线设计 §1）：唤醒词 / 语音命令被助理接管时不进听写状态机，
        // 不预热、不开 PTT 闸；主状态保持 Sleeping。

        // 启动失败时同样不回落听写：记 Warning、播报原因，并消费本次事件（闭环修正方案 §3 A）。
        // IsEnabled=false 的分支行为不变，仍走听写。
        if ((pipelineEvent is WakeWordDetectedEvent or AssistantModeRequestedEvent)
            && _assistant is { IsEnabled: true })
        {
            var start = await _assistant.TryStartAsync(cancellationToken).ConfigureAwait(false);
            if (!start.IsStarted)
            {
                ReportAssistantStartFailure(pipelineEvent, start);
            }
            else
            {
                ReportAssistantStarted();
            }

            return true;
        }

        TransitionResult result;
        try
        {
            result = _machine.Transition(pipelineEvent);
        }
        catch (Exception error)
        {
            _logger.LogError(error, "[Pipeline] {Event} Transition threw exception", eventType);
            _sink.RecordFailure(pipelineEvent, error);
            return true;
        }

        if (!result.Accepted)
        {
            _logger.LogDebug("[Pipeline] {Event} Ignored (prev={Prev}, curr={Curr})", eventType, result.Previous, result.Next);
            _sink.RecordIgnored(pipelineEvent);
            return true;
        }

        if (pipelineEvent is PttPressedEvent)
        {
            var started = _sessions?.TryStart() ?? false;
            _logger.LogInformation("[Pipeline] PttPressed Accepted → TryStart={Started}, {Prev}→{Next}", started, result.Previous, result.Next);
        }
        else
        {
            _logger.LogInformation("[Pipeline] {Event} Accepted: {Prev}→{Next}, effects={Count}", eventType, result.Previous, result.Next, result.Effects.Count);
        }

        try
        {
            _sink.Record(pipelineEvent, result);
        }
        catch (Exception error)
        {
            _logger.LogError(error, "[Pipeline] {Event} sink.Record threw", eventType);
            _sink.RecordFailure(pipelineEvent, error);
        }

        RememberDeferred(pipelineEvent, result);

        if (_executor is not null)
        {
            Exception? transcriptionFailure = null;
            var operation = _channel.BeginOperation(cancellationToken);
            try
            {
                await _executor.ExecuteAsync(pipelineEvent, result, operation.Token).ConfigureAwait(false);
                _logger.LogDebug("[Pipeline] {Event} ExecuteAsync completed", eventType);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested)
            {
                _logger.LogDebug("[Pipeline] {Event} cancelled by an urgent session event", eventType);
            }
            catch (Exception error)
            {
                if (result.Effects.Any(effect => effect is SubmitTranscriptionEffect))
                {
                    transcriptionFailure = error;
                }

                _logger.LogError(error, "[Pipeline] {Event} ExecuteAsync threw exception", eventType);
                _sink.RecordFailure(pipelineEvent, error);
            }
            finally
            {
                _channel.EndOperation(operation);
            }

            if (transcriptionFailure is not null)
            {
                // 唯一消费者处理失败终态，不向可能已满的队列投递恢复事件。
                // 使用异常类型作原因，避免把异常中的用户数据带入状态提示。
                return await HandleAsync(
                    new TranscriptionFailedEvent(transcriptionFailure.GetType().Name),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return !result.Terminate;
    }

    /// <summary>助理启动失败：记录含 Outcome 与 Reason 的 Warning，并把原因播报给用户；不回落听写。</summary>
    private void ReportAssistantStartFailure(PipelineEvent pipelineEvent, AssistantStartResult start)
    {
        _logger.LogWarning(
            "[Pipeline] {Event} 助理启动失败（Outcome={Outcome}, Reason={Reason}），本次唤醒不回落听写。",
            pipelineEvent.GetType().Name, start.Outcome, start.Reason);

        if (_speech is { IsEnabled: true })
        {
            _speech.Enqueue(AssistantSpeechText.FailureAnnouncement(start), CuePriority.High);
        }
    }

    /// <summary>
    /// 助理唤醒成功：播报一句可听确认，让用户知道助理已经在听。
    /// 文案复用 <see cref="AppStateMachine.HotWakeCues"/>，与状态机热唤醒的确认词保持一致。
    /// </summary>
    private void ReportAssistantStarted()
    {
        if (_speech is not { IsEnabled: true })
        {
            return;
        }

        var cues = AppStateMachine.HotWakeCues;
        if (cues.Count == 0)
        {
            return;
        }

        var text = cues[_assistantWakeCueIndex % cues.Count];
        _assistantWakeCueIndex = (_assistantWakeCueIndex + 1) % cues.Count;
        _speech.Enqueue(text, CuePriority.Normal);
    }

    private void RememberDeferred(PipelineEvent pipelineEvent, TransitionResult result)
    {
        if (_deferred is null || pipelineEvent is not SegmentReadyEvent ready || result.Effects.Count > 0)
        {
            return;
        }

        if (ShouldDropDeferred(ready))
        {
            return;
        }

        _deferred.Enqueue(ready.Segment);
    }

    /// <summary>
    /// 预热阶段的语音唤醒段是唤醒词与噪声，不是要转写的内容；
    /// 流式拦截与延迟队列共用这一判断，避免两条路径对同一段给出不同结论。
    /// </summary>
    private bool ShouldDropDeferred(SegmentReadyEvent ready) =>
        _inputMode == InputMode.VoiceWake && _machine.Current.Status == AppState.Warming;
}
