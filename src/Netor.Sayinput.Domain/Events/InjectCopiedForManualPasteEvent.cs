using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

public sealed record InjectCopiedForManualPasteEvent(string Text, string RequestId, InjectOutcome FailureCause = InjectOutcome.SendInputFailed) : PipelineEvent
{
    public override AppStateSnapshot Apply(AppStateSnapshot snapshot) =>
        snapshot with { OutputFailure = FailureCause, OutputCopiedToClipboard = true };
}
