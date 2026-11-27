using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

public sealed record RuntimeCheckFailedEvent(IReadOnlyList<MissingAsset> Missing) : PipelineEvent
{
    public override AppStateSnapshot Apply(AppStateSnapshot snapshot) =>
        snapshot with
        {
            Runtime = new RuntimeReport(false, Missing ?? Array.Empty<MissingAsset>()),
        };
}
