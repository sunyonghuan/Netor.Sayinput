using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Events;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>
/// Receives transition intents from the loop. Implementations must not perform audio, inference, injection, or file I/O in T2.3.
/// </summary>
public interface IPipelineEffectSink
{
    void Record(PipelineEvent source, TransitionResult result);

    void RecordIgnored(PipelineEvent source);

    void RecordFailure(PipelineEvent source, Exception error);
}
