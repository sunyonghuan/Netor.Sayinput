using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

public sealed record IdleTimeoutEvent(string Reason) : PipelineEvent
{
    public override AppStateSnapshot Apply(AppStateSnapshot snapshot) =>
        snapshot with { IsSpeaking = false, TranscriptionFailure = null, TranscriptionFailureDetail = null };
}

