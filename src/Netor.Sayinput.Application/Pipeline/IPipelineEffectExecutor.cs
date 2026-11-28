using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Events;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>执行状态机给出的副作用。不得再调用 Transition。</summary>
public interface IPipelineEffectExecutor
{
    Task ExecuteAsync(PipelineEvent source, TransitionResult result, CancellationToken ct);
}
