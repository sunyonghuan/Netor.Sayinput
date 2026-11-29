using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

public sealed record WakeWordDetectedEvent(string Word, bool ModelLoaded) : PipelineEvent
{
    public override AppStateSnapshot Apply(AppStateSnapshot snapshot) => snapshot with { OutputFailure = null };
}
