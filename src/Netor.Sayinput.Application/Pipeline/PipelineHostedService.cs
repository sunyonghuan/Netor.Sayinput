using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Events;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>
/// Sole reader of pipeline events and sole caller of AppStateMachine.Transition.
/// Consumes, transitions, and records effects. Does not write back or execute side effects.
/// </summary>
public sealed class PipelineHostedService
{
    private readonly PipelineChannel _channel;
    private readonly AppStateMachine _machine;
    private readonly IPipelineEffectSink _sink;

    public PipelineHostedService(
        PipelineChannel channel,
        AppStateMachine machine,
        IPipelineEffectSink? sink = null)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(machine);
        _channel = channel;
        _machine = machine;
        _sink = sink ?? NullPipelineEffectSink.Instance;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var pipelineEvent in _channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!Handle(pipelineEvent))
                    return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private bool Handle(PipelineEvent pipelineEvent)
    {
        TransitionResult result;
        try
        {
            result = _machine.Transition(pipelineEvent);
        }
        catch (Exception error)
        {
            _sink.RecordFailure(pipelineEvent, error);
            return true;
        }

        if (!result.Accepted)
        {
            _sink.RecordIgnored(pipelineEvent);
            return true;
        }

        try
        {
            _sink.Record(pipelineEvent, result);
        }
        catch (Exception error)
        {
            _sink.RecordFailure(pipelineEvent, error);
        }

        return !result.Terminate;
    }
}
