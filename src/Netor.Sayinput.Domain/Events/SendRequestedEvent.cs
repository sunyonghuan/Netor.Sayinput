using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

public sealed record SendRequestedEvent(bool Enter, SendSource Source, string RequestId) : PipelineEvent
{
    public override AppStateSnapshot Apply(AppStateSnapshot snapshot) =>
        snapshot with { OutputFailure = null, OutputCopiedToClipboard = false };
}
