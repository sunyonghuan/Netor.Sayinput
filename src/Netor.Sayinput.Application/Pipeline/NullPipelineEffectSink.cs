using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Events;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>Drops effect intents until a real executor is registered.</summary>
public sealed class NullPipelineEffectSink : IPipelineEffectSink
{
    public static readonly NullPipelineEffectSink Instance = new();

    public void Record(PipelineEvent source, TransitionResult result)
    {
    }

    public void RecordIgnored(PipelineEvent source)
    {
    }

    public void RecordFailure(PipelineEvent source, Exception error)
    {
    }
}
