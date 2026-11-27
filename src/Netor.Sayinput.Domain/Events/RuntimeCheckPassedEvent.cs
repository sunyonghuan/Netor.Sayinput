using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

public sealed record RuntimeCheckPassedEvent : PipelineEvent
{
    public override AppStateSnapshot Apply(AppStateSnapshot snapshot) =>
        snapshot.Runtime == RuntimeReport.Ready
            ? snapshot
            : snapshot with { Runtime = RuntimeReport.Ready };
}
