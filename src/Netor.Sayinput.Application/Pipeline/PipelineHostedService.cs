using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Pipeline;


/// <summary>
/// 唯一读取管道事件并唯一调用 Transition。
/// 效果执行器缺省时只记录，不做采集、推理或注入。
/// </summary>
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
        if (pipelineEvent is PttReleasedEvent && _sessions is not null)
        {
            _logger.LogDebug("[Pipeline] {Event} → OnExternalReleaseAsync", eventType);
            await _sessions.OnExternalReleaseAsync(cancellationToken).ConfigureAwait(false);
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


        if (!result.Accepted)
        {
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
            try
            {
                await _executor.ExecuteAsync(pipelineEvent, result, cancellationToken).ConfigureAwait(false);
                _logger.LogDebug("[Pipeline] {Event} ExecuteAsync completed", eventType);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                _logger.LogError(error, "[Pipeline] {Event} ExecuteAsync threw", eventType);
                _sink.RecordFailure(pipelineEvent, error);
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
