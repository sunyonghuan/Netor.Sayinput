using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

public sealed record PttPressedEvent : PipelineEvent
{
    public override AppStateSnapshot Apply(AppStateSnapshot snapshot) =>
        snapshot with { IsSpeaking = true, OutputFailure = null, OutputCopiedToClipboard = false, TranscriptionFailure = null, TranscriptionFailureDetail = null };
}

