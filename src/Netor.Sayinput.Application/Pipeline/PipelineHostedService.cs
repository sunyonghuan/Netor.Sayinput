using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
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
    private readonly ILogger<PipelineHostedService> _logger;

    public PipelineHostedService(
        PipelineChannel channel,
        AppStateMachine machine,
        IPipelineEffectSink? sink = null,
        IPipelineEffectExecutor? executor = null,
        DeferredSegmentQueue? deferred = null,
        AppOptions? options = null,
        IPttSessionOrchestrator? sessions = null,
        ILogger<PipelineHostedService>? logger = null)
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
        if (pipelineEvent is PttReleasedEvent && _sessions is { IsActive: true })
        {
            await _sessions.StopAsync(cancellationToken).ConfigureAwait(false);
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

    private void RememberDeferred(PipelineEvent pipelineEvent, TransitionResult result)
    {
        if (_deferred is null || pipelineEvent is not SegmentReadyEvent ready || result.Effects.Count > 0)
        {
            return;
        }

        if (_inputMode == InputMode.VoiceWake && result.Previous == AppState.Warming)
        {
            return;
        }

        _deferred.Enqueue(ready.Segment);
    }
}
