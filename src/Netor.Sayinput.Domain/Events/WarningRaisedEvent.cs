using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

public sealed record WarningRaisedEvent(string Text, TimeSpan Duration, string? RequestId = null) : PipelineEvent
{
    public override AppStateSnapshot Apply(AppStateSnapshot snapshot) =>
        snapshot with
        {
            Warning = new WarnMessage(Text, At + Duration),
        };
}
