using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.StateMachine;

public sealed record TransitionResult(
    bool Accepted,
    AppState Previous,
    AppState Next,
    IReadOnlyList<PipelineEffect> Effects,
    bool Terminate = false)
{
    public static readonly TransitionResult Ignored =
        new(false, default, default, Array.Empty<PipelineEffect>());
}
